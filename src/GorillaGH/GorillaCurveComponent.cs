// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Grasshopper.Kernel;
using Rhino.Geometry;

namespace Gorilla.GH
{
  /// <summary>
  /// A curve input of a Gorilla Block. Each block links it to a curve (or polyline)
  /// in the Rhino model; when that curve changes, the block re-runs.
  ///
  /// Outputs the curve and its plane: the curve's own plane when it is planar,
  /// otherwise the best-fit plane with the curve projected onto it.
  /// While authoring, reference or draw a preview curve into the input.
  /// </summary>
  public class GorillaCurveComponent : GH_Component
  {
    public GorillaCurveComponent()
      : base("Gorilla Curve", "Curve",
             "Curve input of a Gorilla Block: each block links a curve or polyline from the Rhino model.\n" +
             "Outputs the curve and its plane (best-fit plane, with the curve projected onto it, when not planar). " +
             "The nickname is the input's name in Gorilla. While authoring, connect a preview curve.",
             GorillaIds.Category, GorillaIds.SubCategory)
    { }

    public override Guid ComponentGuid => GorillaIds.CurveComponent;
    public override GH_Exposure Exposure => GH_Exposure.primary;
    protected override System.Drawing.Bitmap Icon => Icons.Curve;

    protected override void RegisterInputParams(GH_InputParamManager pManager)
    {
      int i = pManager.AddCurveParameter("Preview Curve", "C",
        "Curve used while authoring in Grasshopper. Inside a Gorilla Block, the block's linked curve is used instead.",
        GH_ParamAccess.item);
      pManager[i].Optional = true;
    }

    protected override void RegisterOutputParams(GH_OutputParamManager pManager)
    {
      pManager.AddCurveParameter("Curve", "C", "The curve, lying in the plane.", GH_ParamAccess.item);
      pManager.AddPlaneParameter("Plane", "P",
        "Plane of the curve: origin at the start point, X along the start direction, Z up where possible.",
        GH_ParamAccess.item);
    }

    protected override void SolveInstance(IGH_DataAccess DA)
    {
      Curve curve = null;
      if (!DA.GetData(0, ref curve) || curve == null)
      {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "No curve. Connect a preview curve; Gorilla Blocks supply their own linked curve.");
        return;
      }

      double tol = Rhino.RhinoDoc.ActiveDoc?.ModelAbsoluteTolerance ?? 0.001;
      if (!CurvePlane.TryGet(curve, tol, out Curve planar, out Plane plane, out double deviation))
      {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not find a plane for this curve.");
        return;
      }
      if (deviation > tol)
        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
          $"Curve was not planar: projected onto its best-fit plane (max deviation {deviation:0.###}).");

      Message = planar.IsClosed ? "closed" : "open";
      DA.SetData(0, planar);
      DA.SetData(1, plane);
    }
  }
}
