// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Runs the Python script of a Gorilla definition for one block and turns everything the
  /// script passed to add() into block content, the Python counterpart of GhDefinition.Solve.
  /// </summary>
  internal static class PythonSolver
  {
    public static SolveResult Solve(RhinoDoc doc, GorillaDefinition def, string script, Plane plane,
                                    IDictionary<Guid, string> values, IDictionary<Guid, GeometryBase> linked,
                                    Transform toBlockSpace, out string error)
    {
      var result = new SolveResult();
      double tol = doc.ModelAbsoluteTolerance;

      // Variables: plane + one per declared input (+ <name>_plane for curves and surfaces).
      var vars = new Dictionary<string, object> { ["plane"] = plane };
      foreach (var input in def.Inputs)
      {
        string name = input.GhName;
        values.TryGetValue(input.Id, out string v);
        switch (input.Kind)
        {
          case InputKind.Number:
            double d = input.ToNumber(v);
            vars[name] = input.NumberType == NumberType.Float ? (object)d : (object)(int)Math.Round(d);
            break;
          case InputKind.List:
            vars[name] = input.Normalize(v);
            break;
          case InputKind.Toggle:
            vars[name] = input.ToBool(v);
            break;
          case InputKind.Curve:
          {
            Curve c = linked != null && linked.TryGetValue(input.Id, out GeometryBase g) ? g as Curve : null;
            Plane p = Plane.Unset;
            if (c != null && CurvePlane.TryGet(c, tol, out Curve planar, out p, out _)) c = planar;
            vars[name] = c;
            vars[name + "_plane"] = c != null && p.IsValid ? (object)p : null;
            break;
          }
          case InputKind.Surface:
          {
            Brep b = linked != null && linked.TryGetValue(input.Id, out GeometryBase g) ? g as Brep : null;
            vars[name] = b;
            vars[name + "_plane"] = b != null && SurfacePlane.TryGet(b, out Plane p) ? (object)p : null;
            break;
          }
        }
      }

      var rows = PythonEngine.Run(script, vars, out error);
      if (rows == null) return null;

      foreach (var row in rows)
      {
        OutputSetting setting = def.Outputs.FirstOrDefault(o => o.Name == row.Output);
        if (setting != null && !setting.Enabled) continue;

        GeometryBase geometry = ToGeometry(row.Geometry);
        if (geometry == null)
        {
          result.Warnings.Add($"Skipped an item of type {row.Geometry?.GetType().Name ?? "None"} (not geometry).");
          continue;
        }
        if (!geometry.Transform(toBlockSpace)) continue;

        ObjectAttributes att = doc.CreateDefaultAttributes();
        string layer = !string.IsNullOrWhiteSpace(setting?.Layer) ? setting.Layer.Trim() : row.Layer;
        if (!string.IsNullOrWhiteSpace(layer))
        {
          int index = Layers.Ensure(doc, layer.Trim());
          if (index >= 0) att.LayerIndex = index;
        }
        if (!string.IsNullOrEmpty(row.Name)) att.Name = row.Name;
        if (row.Color != null)
        {
          att.ObjectColor = Color.FromArgb(Clamp(row.Color[0]), Clamp(row.Color[1]), Clamp(row.Color[2]));
          att.ColorSource = ObjectColorSource.ColorFromObject;
        }
        result.Items.Add(new GorillaItem { Geometry = geometry, Attributes = att });
      }
      return result;
    }

    private static int Clamp(int v) => Math.Max(0, Math.Min(255, v));

    /// <summary>Rhino geometry and the common value types (Point3d, Line, Polyline, Circle, Box, …).</summary>
    public static GeometryBase ToGeometry(object o)
    {
      switch (o)
      {
        case GeometryBase g: return g.Duplicate();
        case Point3d p: return new Rhino.Geometry.Point(p);
        case Line l: return new LineCurve(l);
        case Polyline pl: return new PolylineCurve(pl);
        case Circle c: return new ArcCurve(c);
        case Arc a: return new ArcCurve(a);
        case Rectangle3d r: return r.ToNurbsCurve();
        case Box b: return b.ToBrep();
        case Sphere s: return s.ToBrep();
        case Cylinder cy: return cy.ToBrep(true, true);
        case Cone co: return co.ToBrep(true);
        case Torus t: return t.ToNurbsSurface();
        case BoundingBox bb: return bb.ToBrep();
        case Ellipse e: return e.ToNurbsCurve();
        default: return null;
      }
    }
  }

  /// <summary>Finds or creates layers by full path ("Doors::Frame").</summary>
  internal static class Layers
  {
    public static int Ensure(RhinoDoc doc, string fullPath)
    {
      int existing = doc.Layers.FindByFullPath(fullPath, -1);
      if (existing >= 0) return existing;

      Guid parent = Guid.Empty;
      string path = null;
      int index = -1;
      foreach (string part in fullPath.Split(new[] { "::" }, StringSplitOptions.RemoveEmptyEntries))
      {
        path = path == null ? part.Trim() : path + "::" + part.Trim();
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
  }
}
