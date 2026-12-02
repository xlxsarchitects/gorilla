// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input.Custom;
using Rhino.UI;

namespace Gorilla
{
  /// <summary>
  /// Keeps Gorilla Blocks in step with the model:
  ///  - a linked curve changes        → its blocks re-run and sit on the curve's new plane;
  ///  - a curve-linked block is moved → its curves move along, then it re-runs;
  ///  - a curve-linked block is copied (Copy, Array, Paste, …) → the copy gets its own copy of
  ///    the curves and its own block definition, so it is independent of the original;
  ///  - a World-plane block is moved or copied → it re-runs at its new position.
  /// Double-clicking a Gorilla Block opens its Properties page (instead of BlockEdit).
  /// </summary>
  internal sealed class GorillaEvents : MouseCallback
  {
    private readonly HashSet<Guid> _moved = new HashSet<Guid>();
    private readonly HashSet<Guid> _added = new HashSet<Guid>();
    private readonly HashSet<Guid> _curves = new HashSet<Guid>();       // curves changed or added
    private readonly HashSet<Guid> _newCurves = new HashSet<Guid>();    // of which added
    // Rhino moves an object as Replace + Delete + Add with the same id; a copy is only an Add.
    // Everything replaced in the same command was moved, not copied.
    private readonly HashSet<Guid> _replaced = new HashSet<Guid>();
    // Objects Gorilla moved along inside the user's transform (already where they belong).
    private readonly HashSet<Guid> _coMoved = new HashSet<Guid>();
    private RhinoDoc _queueDoc;
    private bool _idleHooked;

    public void Start()
    {
      Enabled = true;
      RhinoDoc.ReplaceRhinoObject += (s, e) => Watch(e.Document, e.NewRhinoObject, added: false);
      RhinoDoc.AddRhinoObject += (s, e) => Watch(e.TheObject?.Document, e.TheObject, added: true);
      RhinoDoc.CloseDocument += (s, e) => { Clear(); GhDefinitionCache.Clear(); };
      Command.UndoRedo += OnUndoRedo;
      Command.EndCommand += OnEndCommand;
      RhinoDoc.BeforeTransformObjects += OnBeforeTransform;
    }

    // --- moving together, inside the user's transform ------------------------------------------
    // Move/Rotate/gumball/...: the block's linked curves and surfaces get the same transform (and a
    // moved curve/surface takes its blocks along) right here, inside the same undo step. Block and
    // geometry then still sit together, so usually no update is needed at all: one Ctrl-Z undoes it.
    private void OnBeforeTransform(object sender, RhinoTransformObjectsEventArgs e)
    {
      if (GorillaService.Busy || _undoing || e.ObjectsWillBeCopied || e.GripCount > 0) return;
      var objects = e.Objects;
      if (objects == null || objects.Length == 0) return;
      RhinoDoc doc = objects[0].Document;
      if (doc == null) return;
      try
      {
        var inList = new HashSet<Guid>(objects.Select(o => o.Id));
        var along = new HashSet<Guid>();
        var linkables = new List<Guid>();
        foreach (var o in objects)
        {
          if (GorillaBlockData.IsGorilla(o))
          {
            var data = GorillaBlockData.Read(o);
            var def = GorillaDefinitions.Find(doc, data.DefinitionId);
            if (def == null) continue;
            foreach (Guid linked in GorillaService.LinkedIds(def, data).Values)
              if (!inList.Contains(linked) && doc.Objects.FindId(linked) != null) along.Add(linked);
          }
          else if (Links.IsLinkable(o)) linkables.Add(o.Id);
        }
        if (linkables.Count > 0)
          foreach (Guid block in GorillaService.BlocksUsing(doc, linkables))
            if (!inList.Contains(block)) along.Add(block);
        if (along.Count == 0) return;

        Transform xform = e.Transform;
        GorillaService.Quietly(() =>
        {
          foreach (Guid id in along)
            if (doc.Objects.Transform(id, xform, true) != Guid.Empty) _coMoved.Add(id);
        });
        _queueDoc = doc;
      }
      catch (Exception ex) { RhinoApp.WriteLine("Gorilla: could not move linked geometry along: " + ex.Message); }
    }

    // --- undo / redo ----------------------------------------------------------------------
    // Undo and redo restore a state that was already consistent (Gorilla's follow-up was part
    // of the same undo step), so nothing that happens during them is a move or a copy.
    private bool _undoing;

    private void OnUndoRedo(object sender, UndoRedoEventArgs e)
    {
      if (e.IsBeginUndo || e.IsBeginRedo) { _undoing = true; Clear(); }
      else if (e.IsEndUndo || e.IsEndRedo) { _undoing = false; Clear(); }
    }

    // --- follow-up inside the user's command -------------------------------------------------
    // When the Move/Rotate/Copy/edit command ends, its undo step is usually still open: doing
    // the follow-up now puts it in that same step, so one Ctrl-Z undoes everything.
    private void OnEndCommand(object sender, CommandEventArgs e)
    {
      var doc = _queueDoc;
      if (_undoing || doc == null || !HasWork) return;
      if (!doc.UndoRecordingIsActive) return; // step already closed: Idle does it as its own step
      try { Process(); }
      catch (Exception ex) { RhinoApp.WriteLine("Gorilla: could not update after the command: " + ex.Message); }
    }

    private bool HasWork => _moved.Count > 0 || _added.Count > 0 || _curves.Count > 0;

    private void Clear() { _moved.Clear(); _added.Clear(); _curves.Clear(); _newCurves.Clear(); _replaced.Clear(); _coMoved.Clear(); }

    private void Watch(RhinoDoc doc, RhinoObject obj, bool added)
    {
      if (GorillaService.Busy || _undoing || doc == null || obj == null || doc.UndoActive) return;
      if (!added) _replaced.Add(obj.Id);
      if (GorillaBlockData.IsGorilla(obj)) (added ? _added : _moved).Add(obj.Id);
      else if (Links.IsLinkable(obj)) { _curves.Add(obj.Id); if (added) _newCurves.Add(obj.Id); }
      else return;
      _queueDoc = doc;
      if (!_idleHooked) { RhinoApp.Idle += OnIdle; _idleHooked = true; }
    }

    private void OnIdle(object sender, EventArgs e)
    {
      if (Command.InCommand() || _undoing) return; // wait until Move/Copy/edit commands have finished
      if (!HasWork) { RhinoApp.Idle -= OnIdle; _idleHooked = false; return; }

      // Changes made outside a command (gumball drags, Properties edits, ...): one undo step.
      var doc = _queueDoc;
      uint undo = doc == null || doc.UndoRecordingIsActive ? 0 : doc.BeginUndoRecord("Gorilla Block follow-up");
      try { Process(); }
      catch (Exception ex) { RhinoApp.WriteLine("Gorilla: could not update: " + ex.Message); }
      finally { if (undo != 0) doc.EndUndoRecord(undo); }
    }

    private void Process()
    {
      if (_idleHooked) { RhinoApp.Idle -= OnIdle; _idleHooked = false; }

      var doc = _queueDoc;
      var moved = _moved.ToList();
      var added = _added.Where(id => !_replaced.Contains(id)).ToList();      // real copies only
      var curves = _curves.ToList();
      var newCurves = new HashSet<Guid>(_newCurves.Where(id => !_replaced.Contains(id)));
      var touched = new HashSet<Guid>(_curves.Concat(_coMoved));
      Clear();
      if (doc == null) return;

      var done = new HashSet<Guid>();

      // 1. Copies first, so they stop pointing at the original's curves.
      foreach (Guid id in added) HandleBlock(doc, id, copied: true, done, touched, newCurves);

      // 2. Blocks moved by the user: their curves move along.
      foreach (Guid id in moved) HandleBlock(doc, id, copied: false, done, touched, newCurves);

      // 3. Curves that changed: their blocks follow.
      if (curves.Count > 0)
        foreach (Guid id in GorillaService.BlocksUsing(doc, curves))
        {
          if (done.Contains(id) || InSync(doc, id)) continue;
          Rebuild(doc, id, null, done);
        }
      doc.Views.Redraw();
    }

    private void HandleBlock(RhinoDoc doc, Guid id, bool copied, HashSet<Guid> done, HashSet<Guid> touched, HashSet<Guid> newCurves)
    {
      if (done.Contains(id) || !(doc.Objects.FindId(id) is InstanceObject inst)) return;
      var data = GorillaBlockData.Read(inst);
      var def = GorillaDefinitions.ForBlock(doc, data);
      if (def == null || !data.GeneratedFor.HasValue) return;
      if (GorillaBlockData.SameXform(data.GeneratedFor.Value, inst.InstanceXform)) return; // opened, undone, pasted in place
      if (!copied && GorillaService.IsInSync(doc, def, data, inst)) return;                // moved together with its geometry
      if (!data.GeneratedFor.Value.TryGetInverse(out Transform fromGenerated)) return;
      Transform delta = inst.InstanceXform * fromGenerated;

      var links = GorillaService.LinkedIds(def, data);
      if (links.Count == 0 && data.LinkedShapes.Count == 0)
      {
        if (def.PlaneMode == PlaneMode.World) Rebuild(doc, id, null, done);
        return;
      }

      // Block with linked curves/surfaces: bring them to where the block went.
      var newLinks = new Dictionary<Guid, Guid>();
      GorillaService.Quietly(() =>
      {
        foreach (var input in def.Inputs.Where(i => i.Visible && i.IsLinked))
        {
          links.TryGetValue(input.Id, out Guid linkedId);
          RhinoObject live = linkedId == Guid.Empty ? null : doc.Objects.FindId(linkedId);

          if (copied)
          {
            // Own copy, from the stored shape: it belongs to where the block was generated, so
            // the same delta places it at the copy (also after block and geometry moved together).
            GeometryBase source = (data.LinkedShapes.TryGetValue(input.Id, out GeometryBase s) ? s : null) ?? live?.Geometry;
            if (source == null) continue;
            GeometryBase dup = source.Duplicate();
            dup.Transform(delta);

            // Copied together with its curve/surface? Then link to that copy instead of making another.
            Guid already = newCurves.FirstOrDefault(c => !newLinks.ContainsValue(c) &&
              Links.SameShape(doc.Objects.FindId(c)?.Geometry, dup, doc.ModelAbsoluteTolerance * 10));
            if (already != Guid.Empty) { newLinks[input.Id] = already; continue; }

            ObjectAttributes att = live?.Attributes.Duplicate() ?? doc.CreateDefaultAttributes();
            att.ObjectId = Guid.Empty;
            Guid newId = doc.Objects.Add(dup, att);
            if (newId != Guid.Empty) newLinks[input.Id] = newId;
          }
          else if (live != null && !touched.Contains(live.Id)) // not if the user moved it too
          {
            doc.Objects.Transform(live.Id, delta, true);
          }
          else if (data.LinkedShapes.TryGetValue(input.Id, out GeometryBase shape))
          {
            GeometryBase dup = shape.Duplicate();
            dup.Transform(delta);
            data.LinkedShapes[input.Id] = dup;
          }
        }
      });

      var shapes = data.LinkedShapes.ToDictionary(kv => kv.Key, kv => kv.Value);
      Rebuild(doc, id, (d, b) =>
      {
        foreach (var kv in newLinks) b.Values[kv.Key] = kv.Value.ToString();
        if (!copied) foreach (var kv in shapes) b.LinkedShapes[kv.Key] = kv.Value;
      }, done);
      if (copied && newLinks.Count > 0)
        RhinoApp.WriteLine($"Gorilla: the copied '{def.Name}' block got its own linked geometry ({newLinks.Count}).");
    }

    private static bool InSync(RhinoDoc doc, Guid id)
    {
      if (!(doc.Objects.FindId(id) is InstanceObject inst)) return true;
      var data = GorillaBlockData.Read(inst);
      var def = GorillaDefinitions.ForBlock(doc, data);
      return def == null || GorillaService.IsInSync(doc, def, data, inst);
    }

    private static void Rebuild(RhinoDoc doc, Guid id, Action<GorillaDefinition, GorillaBlockData> change, HashSet<Guid> done)
    {
      Guid result = GorillaService.Rebuild(doc, id, change, out string error);
      if (result == Guid.Empty) RhinoApp.WriteLine("Gorilla: " + error);
      else { done.Add(result); done.Add(id); }
    }

    // --- double-click ---------------------------------------------------------------------

    protected override void OnMouseDoubleClick(MouseCallbackEventArgs e)
    {
      if (e.MouseButton != MouseButton.Left || Command.InCommand()) return;
      var view = e.View;
      RhinoDoc doc = view?.Document;
      if (doc == null) return;

      Guid id;
      try
      {
        var pick = new PickContext { View = view, PickStyle = PickStyle.PointPick, PickGroupsEnabled = false };
        pick.SetPickTransform(view.ActiveViewport.GetPickTransform(e.ViewportPoint));
        pick.UpdateClippingPlanes();
        RhinoObject hit = doc.Objects.PickObjects(pick)?.Select(r => r.Object()).FirstOrDefault(GorillaBlockData.IsGorilla);
        if (hit == null) return;
        id = hit.Id;
      }
      catch { return; }

      e.Cancel = true;
      void OpenLater(object s, EventArgs a)
      {
        RhinoApp.Idle -= OpenLater;
        CommandHelpers.OpenProperties(doc, id);
      }
      RhinoApp.Idle += OpenLater;
    }
  }
}
