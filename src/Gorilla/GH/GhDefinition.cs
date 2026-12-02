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
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>One piece of block content: geometry in block space plus its attributes.</summary>
  internal sealed class GorillaItem
  {
    public GeometryBase Geometry;
    public ObjectAttributes Attributes;
  }

  internal sealed class SolveResult
  {
    public List<GorillaItem> Items { get; } = new List<GorillaItem>();
    public List<string> Errors { get; } = new List<string>();
    public List<string> Warnings { get; } = new List<string>();
  }

  /// <summary>
  /// A Grasshopper definition opened headlessly (never shown on the canvas) and solved
  /// on demand. Only touch this class after <see cref="GhHost.Ensure"/> succeeded.
  /// </summary>
  internal sealed class GhDefinition
  {
    private readonly GH_Document _doc;
    private readonly DateTime _stamp;
    /// <summary>Gorilla Curve/Surface components whose preview input was replaced by a block's own.</summary>
    private readonly HashSet<Guid> _overridden = new HashSet<Guid>();

    public string Path { get; }
    public int PlaneCount { get; }

    private GhDefinition(string path, GH_Document doc, DateTime stamp)
    {
      Path = path;
      _doc = doc;
      _stamp = stamp;
      PlaneCount = Components(GorillaIds.PlaneComponent).Count();
    }

    public static GhDefinition Get(string path, out string error)
    {
      error = null;
      DateTime stamp = File.GetLastWriteTimeUtc(path);
      if (GhDefinitionCache.Items.TryGetValue(path, out object cached) &&
          cached is GhDefinition def && def._stamp == stamp)
        return def;

      var io = new GH_DocumentIO();
      if (!io.Open(path) || io.Document == null)
      {
        error = $"Could not open Grasshopper file '{path}'.";
        return null;
      }
      GH_Document doc = io.Document;
      doc.Enabled = true;

      def = new GhDefinition(path, doc, stamp);
      if (!def.Components(GorillaIds.OutputComponent).Any())
      {
        error = $"'{System.IO.Path.GetFileName(path)}' has no 'Gorilla Output' component. " +
                "Add one (Gorilla tab in Grasshopper) and connect the geometry for the block. " +
                "If it shows as a missing component, GorillaGH.gha is not installed.";
        return null;
      }
      GhDefinitionCache.Items[path] = def;
      return def;
    }

    // --- scanning ----------------------------------------------------------------------

    /// <summary>Number sliders, value lists and boolean toggles, top-to-bottom as on the canvas.</summary>
    public List<InputSetting> ScanInputs()
    {
      var list = new List<(float y, float x, InputSetting s)>();
      foreach (IGH_DocumentObject obj in _doc.Objects)
      {
        InputSetting s = null;
        switch (obj)
        {
          case GH_NumberSlider slider:
          {
            var b = slider.Slider;
            NumberType nt;
            switch (b.Type)
            {
              case Grasshopper.GUI.Base.GH_SliderAccuracy.Integer: nt = NumberType.Integer; break;
              case Grasshopper.GUI.Base.GH_SliderAccuracy.Even: nt = NumberType.Even; break;
              case Grasshopper.GUI.Base.GH_SliderAccuracy.Odd: nt = NumberType.Odd; break;
              default: nt = NumberType.Float; break;
            }
            s = new InputSetting
            {
              Kind = InputKind.Number,
              NumberType = nt,
              Min = (double)b.Minimum,
              Max = (double)b.Maximum,
              Decimals = b.DecimalPlaces,
              GhDefault = InputSetting.StoreNumber((double)b.Value),
            };
            break;
          }
          case GH_ValueList valueList:
            s = new InputSetting
            {
              Kind = InputKind.List,
              Items = valueList.ListItems.Select(i => i.Name).ToList(),
              GhDefault = valueList.FirstSelectedItem?.Name,
            };
            break;
          case GH_BooleanToggle toggle:
            s = new InputSetting
            {
              Kind = InputKind.Toggle,
              GhDefault = toggle.Value ? "true" : "false",
            };
            break;
        }
        if (s == null && obj is IGH_Component linkComp)
        {
          if (linkComp.ComponentGuid == GorillaIds.CurveComponent)
            s = new InputSetting { Kind = InputKind.Curve, GhDefault = string.Empty };
          else if (linkComp.ComponentGuid == GorillaIds.SurfaceComponent)
            s = new InputSetting { Kind = InputKind.Surface, GhDefault = string.Empty };
        }
        if (s == null) continue;

        s.Id = obj.InstanceGuid;
        s.GhName = string.IsNullOrWhiteSpace(obj.NickName) ? obj.Name : obj.NickName;
        s.DisplayName = s.GhName;
        var pivot = obj.Attributes?.Pivot ?? default;
        list.Add((pivot.Y, pivot.X, s));
      }
      return list.OrderBy(t => t.y).ThenBy(t => t.x).Select(t => t.s).ToList();
    }

    public List<OutputSetting> ScanOutputs() =>
      Components(GorillaIds.OutputComponent)
        .OrderBy(c => c.Attributes?.Pivot.Y ?? 0f).ThenBy(c => c.Attributes?.Pivot.X ?? 0f)
        .Select(c => new OutputSetting
        {
          Id = c.InstanceGuid,
          Name = string.IsNullOrWhiteSpace(c.NickName) ? "Output" : c.NickName,
          Enabled = true,
        })
        .ToList();

    /// <summary>
    /// True when an earlier block replaced a preview curve that this block doesn't
    /// override; the file must then be re-opened to get the authored preview back.
    /// </summary>
    public bool NeedsReload(IDictionary<Guid, GeometryBase> linked) =>
      _overridden.Any(id => linked == null || !linked.ContainsKey(id));

    // --- solving -----------------------------------------------------------------------

    /// <summary>
    /// Sets the inputs and the plane, solves, bakes each enabled Gorilla Output into
    /// <paramref name="rhinoDoc"/> (so layers, materials etc. come out exactly as with a
    /// normal bake), harvests the objects into block space and removes them again.
    /// </summary>
    public SolveResult Solve(RhinoDoc rhinoDoc, Plane plane, IDictionary<Guid, string> values,
                             Transform toBlockSpace, IList<OutputSetting> outputs, IDictionary<Guid, GeometryBase> linked)
    {
      var result = new SolveResult();

      // 1. Inputs
      foreach (IGH_DocumentObject obj in _doc.Objects)
      {
        if (!values.TryGetValue(obj.InstanceGuid, out string v)) continue;
        switch (obj)
        {
          case GH_NumberSlider slider:
            if (InputSetting.TryParseStored(v, out double d))
            {
              decimal dv = (decimal)d;
              if (slider.Slider.Value != dv)
              {
                slider.Slider.Value = dv;
                slider.ExpireSolution(false);
              }
            }
            break;

          case GH_ValueList list:
            int index = list.ListItems.FindIndex(i => i.Name == v);
            if (index >= 0)
            {
              bool already = list.ListItems[index].Selected && list.ListItems.Count(i => i.Selected) == 1;
              if (!already)
              {
                list.SelectItem(index);
                list.ExpireSolution(false);
              }
            }
            break;

          case GH_BooleanToggle toggle:
            bool b = string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
            if (toggle.Value != b)
            {
              toggle.Value = b;
              toggle.ExpireSolution(false);
            }
            break;
        }
      }

      // 1b. Linked curves and surfaces (input space)
      foreach (IGH_Component comp in Components(GorillaIds.CurveComponent))
      {
        if (linked == null || !linked.TryGetValue(comp.InstanceGuid, out GeometryBase g) || !(g is Curve curve)) continue;
        if (comp.Params.Input.Count == 0 || !(comp.Params.Input[0] is Param_Curve curveParam)) continue;
        if (curveParam.SourceCount > 0) curveParam.RemoveAllSources();
        curveParam.PersistentData.Clear();
        curveParam.PersistentData.Append(new GH_Curve(curve));
        curveParam.ExpireSolution(false);
        comp.ExpireSolution(false);
        _overridden.Add(comp.InstanceGuid);
      }
      foreach (IGH_Component comp in Components(GorillaIds.SurfaceComponent))
      {
        if (linked == null || !linked.TryGetValue(comp.InstanceGuid, out GeometryBase g) || !(g is Brep brep)) continue;
        if (comp.Params.Input.Count == 0 || !(comp.Params.Input[0] is Param_Brep brepParam)) continue;
        if (brepParam.SourceCount > 0) brepParam.RemoveAllSources();
        brepParam.PersistentData.Clear();
        brepParam.PersistentData.Append(new GH_Brep(brep));
        brepParam.ExpireSolution(false);
        comp.ExpireSolution(false);
        _overridden.Add(comp.InstanceGuid);
      }

      // 2. Plane
      foreach (IGH_Component comp in Components(GorillaIds.PlaneComponent))
      {
        if (comp.Params.Input.Count == 0 || !(comp.Params.Input[0] is Param_Plane planeParam)) continue;
        if (planeParam.SourceCount > 0) planeParam.RemoveAllSources();
        planeParam.PersistentData.Clear();
        planeParam.PersistentData.Append(new GH_Plane(plane));
        planeParam.ExpireSolution(false);
        comp.ExpireSolution(false);
      }

      // 3. Solve silently
      _doc.NewSolution(false, GH_SolutionMode.Silent);

      foreach (IGH_ActiveObject obj in _doc.ActiveObjects())
      {
        if (obj.RuntimeMessageLevel != GH_RuntimeMessageLevel.Error) continue;
        foreach (string msg in obj.RuntimeMessages(GH_RuntimeMessageLevel.Error))
          result.Errors.Add($"{obj.NickName}: {msg}");
      }

      // 4. Harvest each output
      foreach (IGH_Component comp in Components(GorillaIds.OutputComponent))
      {
        if (comp.Params.Input.Count == 0) continue;
        OutputSetting setting = outputs?.FirstOrDefault(o => o.Id == comp.InstanceGuid);
        if (setting != null && !setting.Enabled) continue;

        int layerOverride = -1;
        if (!string.IsNullOrWhiteSpace(setting?.Layer))
          layerOverride = EnsureLayer(rhinoDoc, setting.Layer.Trim());

        var goos = comp.Params.Input[0].VolatileData.AllData(true).ToList();
        BakeAndHarvest(rhinoDoc, goos, toBlockSpace, layerOverride, result);
      }
      return result;
    }

    private static void BakeAndHarvest(RhinoDoc rhinoDoc, List<IGH_Goo> goos, Transform toBlockSpace, int layerOverride, SolveResult result)
    {
      var baked = new List<Guid>();
      bool redraw = rhinoDoc.Views.RedrawEnabled;
      rhinoDoc.Views.RedrawEnabled = false;
      try
      {
        foreach (IGH_Goo goo in goos)
        {
          if (goo == null || !goo.IsValid) continue;
          ObjectAttributes att = rhinoDoc.CreateDefaultAttributes();

          if (goo is IGH_BakeAwareData bakeable)
          {
            try
            {
              if (bakeable.BakeGeometry(rhinoDoc, att, out Guid id) && id != Guid.Empty)
              {
                baked.Add(id);
                continue;
              }
            }
            catch (Exception ex)
            {
              result.Warnings.Add($"Could not bake {goo.TypeName}: {ex.Message}");
            }
          }

          GeometryBase geom = GH_Convert.ToGeometryBase(goo);
          if (geom != null)
          {
            Guid id = rhinoDoc.Objects.Add(geom, att);
            if (id != Guid.Empty) baked.Add(id);
          }
          else
          {
            result.Warnings.Add($"Skipped non-geometry item of type {goo.TypeName}.");
          }
        }

        foreach (Guid id in baked)
        {
          RhinoObject ro = rhinoDoc.Objects.FindId(id);
          if (ro == null) continue;
          GeometryBase g = ro.Geometry?.Duplicate();
          if (g != null && g.Transform(toBlockSpace))
          {
            ObjectAttributes a = ro.Attributes.Duplicate();
            a.ObjectId = Guid.Empty;
            if (layerOverride >= 0) a.LayerIndex = layerOverride;
            result.Items.Add(new GorillaItem { Geometry = g, Attributes = a });
          }
          rhinoDoc.Objects.Purge(ro);
        }
      }
      finally
      {
        rhinoDoc.Views.RedrawEnabled = redraw;
      }
    }

    /// <summary>Finds or creates a layer by full path ("Doors::Frame").</summary>
    private static int EnsureLayer(RhinoDoc doc, string fullPath)
    {
      int existing = doc.Layers.FindByFullPath(fullPath, -1);
      if (existing >= 0) return existing;

      Guid parent = Guid.Empty;
      string path = null;
      int index = -1;
      foreach (string part in fullPath.Split(new[] { "::" }, StringSplitOptions.RemoveEmptyEntries))
      {
        path = path == null ? part : path + "::" + part;
        index = doc.Layers.FindByFullPath(path, -1);
        if (index < 0)
        {
          var layer = new Layer { Name = part.Trim(), ParentLayerId = parent };
          index = doc.Layers.Add(layer);
          if (index < 0) return -1;
        }
        parent = doc.Layers[index].Id;
      }
      return index;
    }

    private IEnumerable<IGH_Component> Components(Guid componentGuid) =>
      _doc.Objects.OfType<IGH_Component>().Where(c => c.ComponentGuid == componentGuid);
  }
}
