// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Creates and rebuilds Gorilla Blocks. Grasshopper work goes through NoInlining
  /// methods so Grasshopper is guaranteed to be loaded first.
  /// </summary>
  internal static class GorillaService
  {
    /// <summary>True while Gorilla itself changes the document (ignored by the event watcher).</summary>
    public static bool Busy { get; private set; }

    // --- settings ----------------------------------------------------------------------

    /// <summary>New Gorilla Settings for a .gh or .py file, with every input/output at its defaults.</summary>
    public static GorillaDefinition CreateDefinition(RhinoDoc doc, string sourcePath, out string error)
    {
      var def = new GorillaDefinition
      {
        Name = GorillaDefinitions.UniqueName(doc, Path.GetFileNameWithoutExtension(sourcePath), Guid.Empty),
        SourceKindName = GorillaDefinition.IsPythonFile(sourcePath) ? "Python" : "Grasshopper",
      };
      def.SetGhPath(sourcePath, doc);
      if (!SyncWithGrasshopper(doc, def, out error)) return null;
      GorillaDefinitions.Save(doc, def);
      return def;
    }

    /// <summary>New Gorilla Settings with a Python script embedded in the .3dm.</summary>
    public static GorillaDefinition CreateScriptDefinition(RhinoDoc doc, string name, string code)
    {
      var def = new GorillaDefinition
      {
        Name = GorillaDefinitions.UniqueName(doc, name, Guid.Empty),
        SourceKindName = "Python",
        ScriptCode = code ?? PythonHeader.Template,
      };
      SyncWithGrasshopper(doc, def, out _);
      return def;
    }

    /// <summary>
    /// Re-reads the source (.gh file, or the Python script's @-header) and merges new/removed
    /// inputs and outputs into <paramref name="def"/>.
    /// </summary>
    public static bool SyncWithGrasshopper(RhinoDoc doc, GorillaDefinition def, out string error)
    {
      if (def.IsPython)
      {
        string text = def.GetScriptText(doc, out error);
        if (text == null) return false;
        var header = PythonHeader.Parse(text);
        def.Sync(header.Inputs, header.Outputs);
        error = header.Warnings.Count > 0 ? string.Join("\n", header.Warnings) : null;
        return true;
      }
      string path = def.ResolveGhPath(doc);
      if (path == null) { error = $"Grasshopper file not found: {def.GhPath}"; return false; }
      if (!GhHost.Ensure(out error)) return false;
      return SyncCore(def, path, out error);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SyncCore(GorillaDefinition def, string path, out string error)
    {
      var gh = GhDefinition.Get(path, out error);
      if (gh == null) return false;
      def.Sync(gh.ScanInputs(), gh.ScanOutputs());
      return true;
    }

    /// <summary>Imports a .gorilla file into the document (new id if it already exists).</summary>
    public static GorillaDefinition Import(RhinoDoc doc, string file, out string error)
    {
      error = null;
      GorillaDefinition def;
      try { def = GorillaDefinition.FromJson(File.ReadAllText(file)); }
      catch (Exception ex) { error = ex.Message; return null; }
      if (def == null) { error = $"'{Path.GetFileName(file)}' is not a valid Gorilla Settings file."; return null; }

      if (GorillaDefinitions.Find(doc, def.Id) != null) def.Id = Guid.NewGuid();
      def.Name = GorillaDefinitions.UniqueName(doc, def.Name, def.Id);

      // A relative .gh path in the file is relative to the .gorilla file.
      if (def.ResolveGhPath(doc) == null && !string.IsNullOrEmpty(def.GhPath))
      {
        string nextTo = Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileName(def.GhPath));
        if (File.Exists(nextTo)) def.SetGhPath(nextTo, doc);
      }
      GorillaDefinitions.Save(doc, def);
      return def;
    }

    // --- blocks ------------------------------------------------------------------------

    public static Guid Insert(RhinoDoc doc, GorillaDefinition def, Transform placement, string preset,
                              IDictionary<Guid, Guid> curveLinks, out string error) =>
      Insert(doc, def, placement, preset, curveLinks, null, out error);

    /// <summary>Inserts a Gorilla Block with its own values (stored values by input id) from the start.</summary>
    public static Guid Insert(RhinoDoc doc, GorillaDefinition def, Transform placement, string preset,
                              IDictionary<Guid, Guid> curveLinks, IDictionary<Guid, string> values, out string error)
    {
      var data = new GorillaBlockData { DefinitionId = def.Id };
      data.SetPreset(def, preset);
      foreach (var input in def.Inputs.Where(i => i.Visible))
        data.Values[input.Id] = input.EffectiveDefault;
      if (curveLinks != null)
        foreach (var kv in curveLinks) data.Values[kv.Key] = kv.Value == Guid.Empty ? string.Empty : kv.Value.ToString();
      if (values != null)
        foreach (var kv in values) data.SetValue(def, kv.Key, kv.Value);

      Plane? anchor = AnchorPlane(doc, def, data);
      if (anchor.HasValue) placement = Transform.PlaneToPlane(Plane.WorldXY, anchor.Value);

      if (!Build(doc, def, placement, data, out List<GorillaItem> items, out error)) return Guid.Empty;

      using (new BusyScope())
      {
        int index = doc.InstanceDefinitions.Add(NewBlockName(doc, def), Description(def),
          Point3d.Origin, items.Select(i => i.Geometry), items.Select(i => i.Attributes));
        if (index < 0) { error = "Could not create the block definition."; return Guid.Empty; }

        ObjectAttributes att = doc.CreateDefaultAttributes();
        data.WriteTo(att);
        Guid id = doc.Objects.AddInstanceObject(index, placement, att);
        if (id == Guid.Empty) error = "Could not add the Gorilla Block.";
        doc.Views.Redraw();
        return id;
      }
    }

    /// <summary>
    /// Applies <paramref name="change"/> to a block's data, re-runs Grasshopper and rewrites
    /// its geometry. A block that shares its geometry with copies gets its own definition,
    /// so the copies don't change. Returns the id of the (possibly replaced) block.
    /// </summary>
    public static Guid Rebuild(RhinoDoc doc, Guid instanceId, Action<GorillaDefinition, GorillaBlockData> change, out string error)
    {
      error = null;
      if (!(doc.Objects.FindId(instanceId) is InstanceObject inst))
      {
        error = "The Gorilla Block no longer exists.";
        return Guid.Empty;
      }
      GorillaBlockData data = GorillaBlockData.Read(inst);
      GorillaDefinition def = GorillaDefinitions.ForBlock(doc, data);
      if (def == null)
      {
        error = "The Gorilla Settings of this block are missing.";
        return Guid.Empty;
      }
      change?.Invoke(def, data);

      // A block with a linked curve or surface sits on its plane.
      Transform placement = inst.InstanceXform;
      Plane? anchor = AnchorPlane(doc, def, data);
      if (anchor.HasValue) placement = Transform.PlaneToPlane(Plane.WorldXY, anchor.Value);
      bool moved = !GorillaBlockData.SameXform(placement, inst.InstanceXform);

      if (!Build(doc, def, placement, data, out List<GorillaItem> items, out error)) return Guid.Empty;

      // Join the undo step that is open (the user's command); otherwise make one.
      uint undo = doc.UndoRecordingIsActive ? 0 : doc.BeginUndoRecord("Gorilla Block update");
      try
      {
        using (new BusyScope())
        {
          InstanceDefinition idef = inst.InstanceDefinition;
          ObjectAttributes att = inst.Attributes.Duplicate();
          data.WriteTo(att);

          bool shared = idef.GetReferences(0).Length > 1;
          Guid resultId;
          if (!shared)
          {
            if (!doc.InstanceDefinitions.ModifyGeometry(idef.Index, items.Select(i => i.Geometry), items.Select(i => i.Attributes)))
            {
              error = "Could not update the block definition.";
              return Guid.Empty;
            }
            doc.InstanceDefinitions.Modify(idef.Index, idef.Name, Description(def), true);
            resultId = inst.Id;
            if (moved && inst.InstanceXform.TryGetInverse(out Transform undoPlacement))
            {
              Guid t = doc.Objects.Transform(inst.Id, placement * undoPlacement, true);
              if (t != Guid.Empty) resultId = t;
            }
            var target = doc.Objects.FindId(resultId) ?? inst;
            doc.Objects.ModifyAttributes(target, att, true);
          }
          else
          {
            int index = doc.InstanceDefinitions.Add(NewBlockName(doc, def), Description(def),
              Point3d.Origin, items.Select(i => i.Geometry), items.Select(i => i.Attributes));
            if (index < 0) { error = "Could not create the block definition."; return Guid.Empty; }

            bool wasSelected = inst.IsSelected(false) > 0;
            resultId = doc.Objects.AddInstanceObject(index, placement, att);
            doc.Objects.Delete(inst, true);
            if (wasSelected && resultId != Guid.Empty) doc.Objects.Select(resultId, true);
          }
          doc.Views.Redraw();
          return resultId;
        }
      }
      finally
      {
        if (undo != 0) doc.EndUndoRecord(undo);
      }
    }

    /// <summary>Rebuilds every block that uses <paramref name="definitionId"/> (all blocks when empty).</summary>
    public static (int ok, int failed) RebuildAll(RhinoDoc doc, Guid definitionId)
    {
      var ids = AllBlocks(doc)
        .Where(o => definitionId == Guid.Empty || GorillaBlockData.Read(o)?.DefinitionId == definitionId)
        .Select(o => o.Id).ToList();
      int ok = 0, failed = 0;
      foreach (Guid id in ids)
      {
        if (Rebuild(doc, id, null, out string error) != Guid.Empty) ok++;
        else { failed++; RhinoApp.WriteLine("Gorilla: " + error); }
      }
      return (ok, failed);
    }

    public static IEnumerable<RhinoObject> AllBlocks(RhinoDoc doc) =>
      doc.Objects.GetObjectList(new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.InstanceReference })
        .Where(GorillaBlockData.IsGorilla);

    // --- building ----------------------------------------------------------------------

    private static bool Build(RhinoDoc doc, GorillaDefinition def, Transform placement, GorillaBlockData data,
                              out List<GorillaItem> items, out string error)
    {
      items = null;
      string ghPath = null, script = null;
      if (def.IsPython)
      {
        script = def.GetScriptText(doc, out error);
        if (script == null) return false;
      }
      else
      {
        ghPath = def.ResolveGhPath(doc);
        if (ghPath == null) { error = $"Grasshopper file not found: {def.GhPath}"; return false; }
      }

      if (!placement.TryGetInverse(out Transform inverse))
      {
        error = "The block transformation cannot be inverted (zero scale?).";
        return false;
      }
      Plane plane = Plane.WorldXY;
      Transform toBlockSpace;  // generated geometry -> block definition space
      Transform toInputSpace;  // model curves -> the space Grasshopper works in
      if (def.PlaneMode == PlaneMode.World)
      {
        plane.Transform(placement);
        toBlockSpace = inverse;
        toInputSpace = Transform.Identity;
      }
      else
      {
        toBlockSpace = Transform.Identity;
        toInputSpace = inverse;
      }
      var linked = LinkedGeometry(doc, def, data, placement, toInputSpace);

      SolveResult result;
      if (def.IsPython)
      {
        // Inputs come from the script's @-header: pick up edits to the script.
        var header = PythonHeader.Parse(script);
        if (def.Sync(header.Inputs, header.Outputs)) GorillaDefinitions.Save(doc, def);
        foreach (string w in header.Warnings) RhinoApp.WriteLine($"Gorilla ({def.Name}): {w}");
        using (new BusyScope())
          result = PythonSolver.Solve(doc, def, script, plane, data.Resolve(def), linked, toBlockSpace, out error);
        if (result == null) { error = $"Python error in '{def.Name}': {error}"; return false; }
      }
      else
      {
        if (!GhHost.Ensure(out error)) return false;
        using (new BusyScope())
          result = SolveCore(doc, def, ghPath, plane, toBlockSpace, data, linked, out error);
        if (result == null) return false;
      }

      foreach (string w in result.Warnings) RhinoApp.WriteLine("Gorilla: " + w);
      foreach (string e in result.Errors) RhinoApp.WriteLine("Gorilla (Grasshopper error): " + e);

      // Keep the definition (and the copy inside the block) up to date.
      data.DefinitionId = def.Id;
      data.DefinitionSnapshot = def.ToJson(false);
      data.GeneratedFor = def.PlaneMode == PlaneMode.World || def.HasLinkedInputs ? placement : (Transform?)null;
      if (data.Preset != null && def.Preset(data.Preset) == null) data.Preset = null;

      items = result.Items;
      if (items.Count == 0)
      {
        RhinoApp.WriteLine($"Gorilla: '{def.Name}' produced no geometry; showing a placeholder.");
        items.Add(new GorillaItem
        {
          Geometry = new TextDot($"Gorilla Block: {def.Name} (empty)", Point3d.Origin),
          Attributes = doc.CreateDefaultAttributes(),
        });
      }
      return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SolveResult SolveCore(RhinoDoc doc, GorillaDefinition def, string ghPath, Plane plane,
                                         Transform toBlockSpace, GorillaBlockData data,
                                         Dictionary<Guid, GeometryBase> linked, out string error)
    {
      var gh = GhDefinition.Get(ghPath, out error);
      if (gh != null && gh.NeedsReload(linked))
      {
        GhDefinitionCache.Items.Remove(ghPath);
        gh = GhDefinition.Get(ghPath, out error);
      }
      if (gh == null) return null;

      // New/removed sliders etc. in the .gh file are picked up automatically.
      if (def.Sync(gh.ScanInputs(), gh.ScanOutputs()))
        GorillaDefinitions.Save(doc, def);

      if (gh.PlaneCount == 0 && def.PlaneMode == PlaneMode.World)
        RhinoApp.WriteLine($"Gorilla: '{def.Name}' uses World plane but has no Gorilla Plane component.");

      return gh.Solve(doc, plane, data.Resolve(def), toBlockSpace, def.Outputs, linked);
    }

    /// <summary>
    /// The geometry for each visible Gorilla Curve/Surface input: the linked model object, or
    /// its last known shape when it was deleted (or the block came from another file).
    /// Updates the stored shapes. Returned geometry is in Grasshopper's input space.
    /// </summary>
    private static Dictionary<Guid, GeometryBase> LinkedGeometry(RhinoDoc doc, GorillaDefinition def, GorillaBlockData data, Transform placement, Transform toInputSpace)
    {
      var result = new Dictionary<Guid, GeometryBase>();
      var values = data.Resolve(def);
      foreach (var input in def.Inputs.Where(i => i.Visible && i.IsLinked))
      {
        GeometryBase world = null;
        GeometryBase live = Guid.TryParse(values[input.Id], out Guid id) ? Links.Read(doc.Objects.FindId(id), input.Kind) : null;
        if (live != null)
        {
          world = live;
          data.LinkedShapes[input.Id] = live.Duplicate();
        }
        else if (data.LinkedShapes.TryGetValue(input.Id, out GeometryBase last) && last != null)
        {
          world = last.Duplicate();
          // The stored shape belongs to where the block was generated; keep it relative to the block.
          if (data.GeneratedFor.HasValue && data.GeneratedFor.Value.TryGetInverse(out Transform fromGenerated))
            world.Transform(placement * fromGenerated);
          if (id != Guid.Empty)
            RhinoApp.WriteLine($"Gorilla: the {Links.Noun(input.Kind)} linked to '{input.Label}' of '{def.Name}' is gone; using its last shape.");
        }
        if (world == null) continue; // not linked: Grasshopper's preview geometry is used
        world.Transform(toInputSpace);
        result[input.Id] = world;
      }
      foreach (Guid stale in data.LinkedShapes.Keys.Where(k => def.Input(k)?.IsLinked != true).ToList())
        data.LinkedShapes.Remove(stale);
      return result;
    }

    /// <summary>
    /// The plane a block with linked geometry sits on: the plane of the first linked curve or
    /// surface that still exists in the model. Null when nothing is linked.
    /// </summary>
    public static Plane? AnchorPlane(RhinoDoc doc, GorillaDefinition def, GorillaBlockData data)
    {
      var values = data.Resolve(def);
      foreach (var input in def.Inputs.Where(i => i.Visible && i.IsLinked))
      {
        if (!Guid.TryParse(values[input.Id], out Guid id)) continue;
        var g = Links.Read(doc.Objects.FindId(id), input.Kind);
        if (g != null && Links.TryPlane(g, doc.ModelAbsoluteTolerance, out Plane plane)) return plane;
      }
      return null;
    }

    /// <summary>
    /// True when a block still matches its linked geometry, so it needs no update: in Block
    /// plane mode the linked curves/surfaces sit where they were relative to the block (e.g.
    /// block and curve moved together); in World plane mode nothing moved at all.
    /// </summary>
    public static bool IsInSync(RhinoDoc doc, GorillaDefinition def, GorillaBlockData data, InstanceObject inst)
    {
      Transform now = inst.InstanceXform;
      var links = LinkedIds(def, data);
      if (!data.GeneratedFor.HasValue) return def.PlaneMode == PlaneMode.Block && links.Count == 0;
      Transform then = data.GeneratedFor.Value;
      double tol = doc.ModelAbsoluteTolerance * 10;

      bool world = def.PlaneMode == PlaneMode.World;
      if (world && !GorillaBlockData.SameXform(then, now)) return false;
      if (!now.TryGetInverse(out Transform invNow) || !then.TryGetInverse(out Transform invThen)) return false;

      foreach (var kv in links)
      {
        var input = def.Input(kv.Key);
        GeometryBase live = input == null ? null : Links.Read(doc.Objects.FindId(kv.Value), input.Kind);
        if (live == null) continue; // deleted: its last shape moves with the block
        if (!data.LinkedShapes.TryGetValue(kv.Key, out GeometryBase stored) || stored == null) return false;
        GeometryBase a = live.Duplicate(), b = stored.Duplicate();
        if (!world) { a.Transform(invNow); b.Transform(invThen); }
        if (!Links.SameShape(a, b, tol)) return false;
      }
      return true;
    }

    /// <summary>Ids of the model objects a block is linked to, per input.</summary>
    public static Dictionary<Guid, Guid> LinkedIds(GorillaDefinition def, GorillaBlockData data)
    {
      var values = data.Resolve(def);
      var result = new Dictionary<Guid, Guid>();
      foreach (var input in def.Inputs.Where(i => i.Visible && i.IsLinked))
        if (Guid.TryParse(values[input.Id], out Guid id) && id != Guid.Empty) result[input.Id] = id;
      return result;
    }

    /// <summary>Runs an action that changes the document without the watcher reacting to it.</summary>
    public static void Quietly(Action action)
    {
      using (new BusyScope()) action();
    }

    /// <summary>Blocks whose geometry uses one of the given model objects (curves, surfaces).</summary>
    public static List<Guid> BlocksUsing(RhinoDoc doc, ICollection<Guid> objectIds)
    {
      var keys = new HashSet<string>(objectIds.Select(g => g.ToString()));
      return AllBlocks(doc)
        .Where(o => GorillaBlockData.Read(o)?.Values.Values.Any(keys.Contains) == true)
        .Select(o => o.Id).ToList();
    }

    private static string NewBlockName(RhinoDoc doc, GorillaDefinition def)
    {
      string clean = new string((def.Name ?? "Block").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
      if (clean.Length == 0) clean = "Block";
      string root = "Gorilla Block - " + clean;
      for (int i = 1; ; i++)
      {
        string name = $"{root} {i:000}";
        if (doc.InstanceDefinitions.Find(name) == null) return name;
      }
    }

    private static string Description(GorillaDefinition def) =>
      $"Gorilla Block '{def.Name}', generated by {def.SourceLabel}. " +
      "Edit it from the Gorilla page in Properties, not with BlockEdit.";

    private sealed class BusyScope : IDisposable
    {
      private readonly bool _previous;
      public BusyScope() { _previous = Busy; Busy = true; }
      public void Dispose() => Busy = _previous;
    }
  }
}
