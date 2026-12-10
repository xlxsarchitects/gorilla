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
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace Gorilla
{
  /// <summary>Selection filter that only accepts Gorilla Blocks.</summary>
  internal sealed class GetGorillaBlock : GetObject
  {
    public GetGorillaBlock()
    {
      GeometryFilter = ObjectType.InstanceReference;
      SubObjectSelect = false;
    }

    public override bool CustomGeometryFilter(RhinoObject rhObject, GeometryBase geometry, ComponentIndex componentIndex) =>
      GorillaBlockData.IsGorilla(rhObject);
  }

  internal static class CommandHelpers
  {
    public static Result Fail(string message)
    {
      RhinoApp.WriteLine("Gorilla: " + message);
      return Result.Failure;
    }

    public static GorillaDefinition DefinitionFromFile(RhinoDoc doc, string path, out string error)
    {
      error = null;
      if (!File.Exists(path)) { error = $"File not found: {path}"; return null; }
      if (string.Equals(Path.GetExtension(path), ".gorilla", StringComparison.OrdinalIgnoreCase))
        return GorillaService.Import(doc, path, out error);

      // Re-use existing settings for the same .gh file.
      var existing = GorillaDefinitions.All(doc).FirstOrDefault(d =>
        string.Equals(d.ResolveGhPath(doc), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
      return existing ?? GorillaService.CreateDefinition(doc, path, out error);
    }

    /// <summary>Asks for one curve (polylines included) or surface. Enter returns id Empty when allowed.</summary>
    public static (Result result, Guid id, GeometryBase geometry) GetLinked(InputKind kind, string prompt, bool acceptNothing)
    {
      var go = new GetObject();
      go.SetCommandPrompt(prompt);
      go.GeometryFilter = Links.Filter(kind);
      go.SubObjectSelect = false;
      go.EnablePreSelect(false, true);
      go.DeselectAllBeforePostSelect = false;
      go.AcceptNothing(acceptNothing);
      GetResult r = go.Get();
      if (r == GetResult.Nothing) return (Result.Nothing, Guid.Empty, null);
      if (r != GetResult.Object) return (Result.Cancel, Guid.Empty, null);
      return (Result.Success, go.Object(0).ObjectId, Links.Read(go.Object(0).Object(), kind));
    }

    /// <summary>Curves and surfaces that were selected when the command started.</summary>
    public static List<RhinoObject> PreselectedLinkables(RhinoDoc doc) =>
      doc.Objects.GetSelectedObjects(false, false).Where(Links.IsLinkable).ToList();

    /// <summary>
    /// Takes the first preselected object that fits <paramref name="input"/> (a curve for a curve
    /// input, a surface/polysurface/extrusion for a surface input) out of <paramref name="pool"/>.
    /// </summary>
    public static (Guid id, GeometryBase geometry) TakePreselected(List<RhinoObject> pool, InputSetting input)
    {
      foreach (var o in pool)
      {
        GeometryBase g = Links.Read(o, input.Kind);
        if (g == null) continue;
        pool.Remove(o);
        RhinoApp.WriteLine($"Gorilla: using the selected {Links.Noun(input.Kind)} for '{input.Label}'.");
        return (o.Id, g);
      }
      return (Guid.Empty, null);
    }

    public static void OpenProperties(RhinoDoc doc, Guid id)
    {
      doc.Objects.UnselectAll();
      doc.Objects.Select(id, true);
      doc.Views.Redraw();
      Rhino.UI.Panels.OpenPanel(Rhino.UI.PanelIds.ObjectProperties);
    }
  }

  // ---------------------------------------------------------------------------
  // GorillaInsert
  // ---------------------------------------------------------------------------
  public class GorillaInsertCommand : Command
  {
    public override string EnglishName => "GorillaInsert";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      // Curves/surfaces selected before the command are used for the block's curve/surface inputs.
      var preselected = CommandHelpers.PreselectedLinkables(doc);
      GorillaDefinition def;
      string error;
      var defs = GorillaDefinitions.All(doc);
      const string browse = "Browse for a .gh, .py or .gorilla file…";

      if (mode == RunMode.Interactive)
      {
        string choice = browse;
        if (defs.Count > 0)
        {
          var items = defs.Select(d => d.Name).Concat(new[] { browse }).ToList();
          choice = Rhino.UI.Dialogs.ShowListBox("Gorilla Insert", "Which Gorilla Block?", items, items[0]) as string;
          if (choice == null) return Result.Cancel;
        }
        if (choice == browse)
        {
          var fd = new Rhino.UI.OpenFileDialog
          {
            Title = "Grasshopper definition, Python script or Gorilla Settings",
            Filter = "Grasshopper, Python or Gorilla (*.gh;*.ghx;*.py;*.gorilla)|*.gh;*.ghx;*.py;*.gorilla",
          };
          if (!fd.ShowOpenDialog()) return Result.Cancel;
          def = CommandHelpers.DefinitionFromFile(doc, fd.FileName, out error);
        }
        else
        {
          def = defs.First(d => d.Name == choice);
          error = null;
        }
      }
      else
      {
        var gs = new GetString();
        gs.SetCommandPrompt("Gorilla definition name, or path to a .gh/.py/.gorilla file");
        if (gs.Get() != GetResult.String) return Result.Cancel;
        string text = gs.StringResult().Trim().Trim('"');
        def = defs.FirstOrDefault(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase))
              ?? CommandHelpers.DefinitionFromFile(doc, text, out error);
        error = def == null ? $"No Gorilla definition or file '{text}'." : null;
      }
      if (def == null) return CommandHelpers.Fail(error ?? "Nothing to insert.");

      // Preset (if any)
      string preset = null;
      if (def.Presets.Count > 0)
      {
        var go = new GetOption();
        go.SetCommandPrompt("Preset");
        var names = new List<string> { "Custom" };
        names.AddRange(def.Presets.Select(p => p.Name));
        int listIndex = go.AddOptionList("Preset", names.Select(OptionName).ToArray(), 1);
        go.AcceptNothing(true);
        int current = 1;
        while (true)
        {
          go.SetCommandPromptDefault(names[current]);
          GetResult r = go.Get();
          if (r == GetResult.Cancel) return Result.Cancel;
          if (r == GetResult.Option && go.OptionIndex() == listIndex) { current = go.Option().CurrentListOptionIndex; continue; }
          break;
        }
        preset = current == 0 ? null : def.Presets[current - 1].Name;
      }

      // One curve/surface input and several of those selected: one Gorilla Block per object.
      var linkedInputs = def.Inputs.Where(i => i.Visible && i.IsLinked).ToList();
      if (linkedInputs.Count == 1)
      {
        var only = linkedInputs[0];
        var fitting = preselected.Where(o => Links.Read(o, only.Kind) != null).ToList();
        if (fitting.Count > 1)
        {
          int ok = 0, failed = 0;
          doc.Objects.UnselectAll();
          foreach (var o in fitting)
          {
            GeometryBase g = Links.Read(o, only.Kind);
            if (!Links.TryPlane(g, doc.ModelAbsoluteTolerance, out Plane p)) { failed++; continue; }
            var links = new Dictionary<Guid, Guid> { [only.Id] = o.Id };
            Guid placed = GorillaService.Insert(doc, def, Transform.PlaneToPlane(Plane.WorldXY, p), preset, links, out error);
            if (placed == Guid.Empty) { failed++; RhinoApp.WriteLine("Gorilla: " + error); }
            else { ok++; doc.Objects.Select(placed, true); }
          }
          doc.Views.Redraw();
          RhinoApp.WriteLine($"Gorilla: inserted {ok} Gorilla Block{(ok == 1 ? "" : "s")} '{def.Name}', one per selected {Links.Noun(only.Kind)}" +
                             (failed > 0 ? $"; {failed} failed." : "."));
          return ok > 0 ? Result.Success : Result.Failure;
        }
      }

      // Curves and surfaces: selected ones fill the inputs in order, the rest are asked for.
      var curveLinks = new Dictionary<Guid, Guid>();
      Plane? curvePlane = null;
      foreach (var input in def.Inputs.Where(i => i.Visible && i.IsLinked))
      {
        string noun = Links.Noun(input.Kind);
        var (pickedId, picked) = CommandHelpers.TakePreselected(preselected, input);
        if (pickedId == Guid.Empty)
        {
          doc.Objects.UnselectAll();
          var gc = CommandHelpers.GetLinked(input.Kind, $"{char.ToUpper(noun[0]) + noun.Substring(1)} for '{input.Label}' <Grasshopper preview>", acceptNothing: true);
          if (gc.result == Result.Cancel) return Result.Cancel;
          if (gc.id == Guid.Empty) continue;
          (pickedId, picked) = (gc.id, gc.geometry);
        }
        curveLinks[input.Id] = pickedId;
        if (curvePlane == null && Links.TryPlane(picked, doc.ModelAbsoluteTolerance, out Plane cp))
          curvePlane = cp;
      }

      // Linked geometry places the block on its plane: no need to ask.
      if (curvePlane.HasValue)
      {
        Guid placed = GorillaService.Insert(doc, def, Transform.PlaneToPlane(Plane.WorldXY, curvePlane.Value), preset, curveLinks, out error);
        if (placed == Guid.Empty) return CommandHelpers.Fail(error);
        RhinoApp.WriteLine($"Gorilla: inserted Gorilla Block '{def.Name}' on the linked geometry. It follows it when it changes.");
        return Result.Success;
      }

      // Placement
      var gp = new GetPoint();
      gp.SetCommandPrompt($"Insertion point of Gorilla Block '{def.Name}'");
      if (gp.Get() != GetResult.Point) return Result.Cancel;
      Point3d origin = gp.Point();
      Plane cplane = gp.View()?.ActiveViewport.ConstructionPlane() ?? Plane.WorldXY;

      var gx = new GetPoint();
      gx.SetCommandPrompt("Direction of the block's X axis <CPlane X>");
      gx.SetBasePoint(origin, true);
      gx.DrawLineFromPoint(origin, true);
      gx.AcceptNothing(true);
      GetResult rx = gx.Get();
      if (rx == GetResult.Cancel) return Result.Cancel;

      var plane = new Plane(origin, cplane.XAxis, cplane.YAxis);
      if (rx == GetResult.Point)
      {
        Vector3d x = gx.Point() - origin;
        x -= (x * cplane.ZAxis) * cplane.ZAxis;
        if (x.Unitize()) plane = new Plane(origin, x, Vector3d.CrossProduct(cplane.ZAxis, x));
      }

      Guid id = GorillaService.Insert(doc, def, Transform.PlaneToPlane(Plane.WorldXY, plane), preset, curveLinks, out error);
      if (id == Guid.Empty) return CommandHelpers.Fail(error);

      RhinoApp.WriteLine($"Gorilla: inserted Gorilla Block '{def.Name}'. Edit its values on the Gorilla Block page in Properties (or double-click it).");
      return Result.Success;
    }

    private static string OptionName(string s)
    {
      var clean = new string((s ?? "").Where(char.IsLetterOrDigit).ToArray());
      return clean.Length == 0 ? "Preset" : clean;
    }
  }

  // ---------------------------------------------------------------------------
  // GorillaSettings
  // ---------------------------------------------------------------------------
  public class GorillaSettingsCommand : Command
  {
    public override string EnglishName => "GorillaSettings";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      // Start on the settings of the selected block, if any.
      Guid select = doc.Objects.GetSelectedObjects(false, false)
        .Select(GorillaBlockData.Read).FirstOrDefault(d => d != null)?.DefinitionId ?? Guid.Empty;

      var dlg = new GorillaSettingsDialog(doc, select);
      if (!dlg.ShowModal(Rhino.UI.RhinoEtoApp.MainWindow)) return Result.Cancel;

      foreach (Guid id in dlg.Changed)
      {
        var (ok, failed) = GorillaService.RebuildAll(doc, id);
        if (ok + failed > 0)
          RhinoApp.WriteLine($"Gorilla: updated {ok} block(s) of '{GorillaDefinitions.Find(doc, id)?.Name}'" + (failed > 0 ? $", {failed} failed." : "."));
      }
      doc.Views.Redraw();
      return Result.Success;
    }
  }

  // ---------------------------------------------------------------------------
  // GorillaEdit: opens Properties; -GorillaEdit asks values on the command line
  // ---------------------------------------------------------------------------
  public class GorillaEditCommand : Command
  {
    public override string EnglishName => "GorillaEdit";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var go = new GetGorillaBlock();
      go.SetCommandPrompt("Select a Gorilla Block to edit");
      go.EnablePreSelect(true, true);
      if (go.Get() != GetResult.Object) return Result.Cancel;
      RhinoObject obj = go.Object(0).Object();

      if (mode == RunMode.Interactive)
      {
        CommandHelpers.OpenProperties(doc, obj.Id);
        RhinoApp.WriteLine("Gorilla: edit the values on the Gorilla Block page of the Properties panel.");
        return Result.Success;
      }

      var data = GorillaBlockData.Read(obj);
      var def = GorillaDefinitions.ForBlock(doc, data);
      if (def == null) return CommandHelpers.Fail("The Gorilla Settings of this block are missing.");

      string preset = data.Preset;
      if (def.Presets.Count > 0)
      {
        var gs = new GetString();
        gs.SetCommandPrompt($"Preset ({string.Join(", ", def.Presets.Select(p => p.Name))}, or Custom)");
        gs.SetDefaultString(data.Preset ?? "Custom");
        gs.AcceptNothing(true);
        GetResult r = gs.Get();
        if (r == GetResult.Cancel) return Result.Cancel;
        if (r == GetResult.String)
        {
          string text = gs.StringResult().Trim();
          preset = def.Preset(text)?.Name;
        }
      }

      var probe = data.Clone();
      probe.SetPreset(def, preset);
      var resolved = probe.Resolve(def);
      var values = new Dictionary<Guid, string>();
      foreach (var input in def.Inputs.Where(i => i.Visible))
      {
        if (preset != null && def.IsPresetInput(input.Id)) continue; // set by the preset
        if (input.IsLinked) continue;                                 // use GorillaLink
        string current = resolved[input.Id];
        if (input.Kind == InputKind.Number)
        {
          var gn = new GetNumber();
          gn.SetCommandPrompt($"{input.Label} ({input.RangeText})");
          gn.SetDefaultNumber(input.ToNumber(current));
          gn.SetLowerLimit(input.Min, false);
          gn.SetUpperLimit(input.Max, false);
          gn.AcceptNothing(true);
          GetResult r = gn.Get();
          if (r == GetResult.Cancel) return Result.Cancel;
          values[input.Id] = r == GetResult.Number ? InputSetting.StoreNumber(input.Snap(gn.Number())) : current;
        }
        else
        {
          var gs = new GetString();
          gs.SetCommandPrompt($"{input.Label} ({input.RangeText})");
          gs.SetDefaultString(current);
          gs.AcceptNothing(true);
          GetResult r = gs.Get();
          if (r == GetResult.Cancel) return Result.Cancel;
          values[input.Id] = r == GetResult.String ? (input.FromUser(gs.StringResult()) ?? current) : current;
        }
      }

      Guid result = GorillaService.Rebuild(doc, obj.Id, (d, b) =>
      {
        b.SetPreset(d, preset);
        foreach (var kv in values)
          if (!(b.Preset != null && d.IsPresetInput(kv.Key))) b.Values[kv.Key] = kv.Value;
      }, out string error);
      return result == Guid.Empty ? CommandHelpers.Fail(error) : Result.Success;
    }
  }

  // ---------------------------------------------------------------------------
  // GorillaLink: link a model curve or surface to a Gorilla Curve/Surface input
  // ---------------------------------------------------------------------------
  public class GorillaLinkCommand : Command
  {
    public override string EnglishName => "GorillaLink";

    /// <summary>Set by the Properties page so the right input is used without asking.</summary>
    internal static Guid PreferredInput = Guid.Empty;

    /// <summary>Restricts the inputs offered (GorillaSetCurve: curves only).</summary>
    private protected virtual bool Offers(InputSetting input) => input.IsLinked;

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      Guid preferred = PreferredInput;
      PreferredInput = Guid.Empty;
      var preselected = CommandHelpers.PreselectedLinkables(doc);

      var go = new GetGorillaBlock();
      go.SetCommandPrompt("Select Gorilla Blocks to link a curve or surface to");
      go.EnablePreSelect(true, true);
      if (go.GetMultiple(1, 0) != GetResult.Object) return Result.Cancel;
      var blocks = go.Objects().Select(o => o.ObjectId).ToList();

      var first = GorillaBlockData.Read(go.Object(0).Object());
      var def = GorillaDefinitions.ForBlock(doc, first);
      if (def == null) return CommandHelpers.Fail("The Gorilla Settings of this block are missing.");
      var inputs = def.Inputs.Where(i => i.Visible && Offers(i)).ToList();
      if (inputs.Count == 0) return CommandHelpers.Fail($"'{def.Name}' has no Gorilla Curve or Gorilla Surface inputs.");

      InputSetting input = inputs.FirstOrDefault(i => i.Id == preferred);
      if (input == null && inputs.Count == 1) input = inputs[0];
      if (input == null)
      {
        var gs = new GetString();
        gs.SetCommandPrompt($"Which input ({string.Join(", ", inputs.Select(i => i.Label))})");
        gs.SetDefaultString(inputs[0].Label);
        gs.AcceptNothing(true);
        GetResult r = gs.Get();
        if (r == GetResult.Cancel) return Result.Cancel;
        string text = r == GetResult.String ? gs.StringResult().Trim() : inputs[0].Label;
        input = inputs.FirstOrDefault(i => string.Equals(i.Label, text, StringComparison.OrdinalIgnoreCase));
        if (input == null) return CommandHelpers.Fail($"No input '{text}'.");
      }

      string noun = Links.Noun(input.Kind);
      var (preId, preGeometry) = CommandHelpers.TakePreselected(preselected, input);
      var gc = (result: Result.Success, id: preId, geometry: preGeometry);
      if (preId == Guid.Empty)
      {
        doc.Objects.UnselectAll();
        gc = CommandHelpers.GetLinked(input.Kind,
          $"{char.ToUpper(noun[0]) + noun.Substring(1)} for '{input.Label}' <unlink: use Grasshopper preview>", acceptNothing: true);
        if (gc.result == Result.Cancel) return Result.Cancel;
      }

      int ok = 0;
      foreach (Guid id in blocks)
      {
        Guid result = GorillaService.Rebuild(doc, id, (d, b) =>
        {
          if (d.Id != def.Id) return;
          b.Values[input.Id] = gc.id == Guid.Empty ? string.Empty : gc.id.ToString();
          if (gc.id == Guid.Empty) b.LinkedShapes.Remove(input.Id);
        }, out string error);
        if (result == Guid.Empty) RhinoApp.WriteLine("Gorilla: " + error);
        else { ok++; doc.Objects.Select(result, true); }
      }
      RhinoApp.WriteLine(gc.id == Guid.Empty
        ? $"Gorilla: unlinked '{input.Label}' on {ok} block(s)."
        : $"Gorilla: linked the {noun} to '{input.Label}' on {ok} block(s). They update when it changes.");
      return ok > 0 ? Result.Success : Result.Failure;
    }
  }

  /// <summary>Kept from 0.3 so existing scripts and toolbar buttons still work.</summary>
  public class GorillaSetCurveCommand : GorillaLinkCommand
  {
    public override string EnglishName => "GorillaSetCurve";
    private protected override bool Offers(InputSetting input) => input.Kind == InputKind.Curve;
  }

  // ---------------------------------------------------------------------------
  // GorillaUpdate: re-run (e.g. after the .gh file changed)
  // ---------------------------------------------------------------------------
  public class GorillaUpdateCommand : Command
  {
    public override string EnglishName => "GorillaUpdate";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var go = new GetGorillaBlock();
      go.SetCommandPrompt("Select Gorilla Blocks to update <All>");
      go.EnablePreSelect(true, true);
      go.AcceptNothing(true);
      GetResult r = go.GetMultiple(1, 0);
      if (r == GetResult.Cancel) return Result.Cancel;

      List<Guid> ids = r == GetResult.Object
        ? go.Objects().Select(o => o.ObjectId).ToList()
        : GorillaService.AllBlocks(doc).Select(o => o.Id).ToList();

      GhDefinitionCache.Clear(); // always re-read the .gh files
      int ok = 0, failed = 0;
      foreach (Guid id in ids)
      {
        if (GorillaService.Rebuild(doc, id, null, out string error) != Guid.Empty) ok++;
        else { failed++; RhinoApp.WriteLine("Gorilla: " + error); }
      }
      RhinoApp.WriteLine($"Gorilla: updated {ok} Gorilla Block{(ok == 1 ? "" : "s")}" + (failed > 0 ? $", {failed} failed." : "."));
      return failed > 0 && ok == 0 ? Result.Failure : Result.Success;
    }
  }

  // ---------------------------------------------------------------------------
  // GorillaOpenGrasshopper
  // ---------------------------------------------------------------------------
  public class GorillaOpenGrasshopperCommand : Command
  {
    public override string EnglishName => "GorillaOpenGrasshopper";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var go = new GetGorillaBlock();
      go.SetCommandPrompt("Select a Gorilla Block");
      go.EnablePreSelect(true, true);
      if (go.Get() != GetResult.Object) return Result.Cancel;

      var def = GorillaDefinitions.ForBlock(doc, GorillaBlockData.Read(go.Object(0).Object()));
      if (def == null) return CommandHelpers.Fail("The Gorilla Settings of this block are missing.");

      if (def.IsEmbeddedScript)
      {
        // The script lives in the .3dm: edit it on the Script tab of Gorilla Settings.
        RhinoApp.RunScript("_GorillaSettings", false);
        return Result.Success;
      }

      string path = def.ResolveGhPath(doc);
      if (path == null) return CommandHelpers.Fail($"Source file not found: {def.GhPath}");

      if (def.IsPython)
      {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { return CommandHelpers.Fail($"Could not open {path}: {ex.Message}"); }
        RhinoApp.WriteLine("Gorilla: after saving the script, run GorillaUpdate to refresh the blocks.");
        return Result.Success;
      }

      RhinoApp.RunScript($"_-Grasshopper _Document _Open \"{path}\" _Enter", false);
      RhinoApp.WriteLine("Gorilla: after saving changes in Grasshopper, run GorillaUpdate to refresh the blocks.");
      return Result.Success;
    }
  }

  // ---------------------------------------------------------------------------
  // SelGorillaBlock
  // ---------------------------------------------------------------------------
  public class SelGorillaBlockCommand : Command
  {
    public override string EnglishName => "SelGorillaBlock";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      int n = 0;
      foreach (var o in GorillaService.AllBlocks(doc))
        if (o.IsSelectable() && doc.Objects.Select(o.Id, true)) n++;
      doc.Views.Redraw();
      RhinoApp.WriteLine(n == 0 ? "Gorilla: no Gorilla Blocks to select." : $"Gorilla: {n} Gorilla Block{(n == 1 ? "" : "s")} added to the selection.");
      return Result.Success;
    }
  }
}

namespace Gorilla
{
  // ---------------------------------------------------------------------------
  // GorillaApi: the JSON API on the command line (for scripts, macros and AI agents)
  // ---------------------------------------------------------------------------
  public class GorillaApiCommand : Command
  {
    public override string EnglishName => "GorillaApi";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
      var ga = new GetString();
      ga.SetCommandPrompt("Action (help, describe, define, configure, insert, edit, update)");
      ga.SetDefaultString("describe");
      ga.AcceptNothing(true);
      GetResult r = ga.Get();
      if (r == GetResult.Cancel) return Result.Cancel;
      string action = r == GetResult.String ? ga.StringResult().Trim() : "describe";

      string json = "{}";
      if (!action.Equals("help", StringComparison.OrdinalIgnoreCase))
      {
        var gj = new GetString();
        gj.SetCommandPrompt("JSON request (single quotes are fine)");
        gj.SetDefaultString("{}");
        gj.AcceptNothing(true);
        GetResult rj = gj.GetLiteralString();
        if (rj == GetResult.Cancel) return Result.Cancel;
        if (rj == GetResult.String) json = gj.StringResult();
      }

      string result = GorillaApi.Run(doc, action, json);
      // One line, with a fixed prefix, so a script or agent can find it in the command history.
      RhinoApp.WriteLine("GORILLA_RESULT " + result);
      return result.StartsWith("{\"ok\":true") ? Result.Success : Result.Failure;
    }
  }
}
