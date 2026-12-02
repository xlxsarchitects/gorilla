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
  /// A surface input of a Gorilla Block. Each block links it to a surface or polysurface in
  /// the Rhino model; when that surface changes, the block re-runs.
  ///
  /// Outputs the surface and its plane: origin in the middle of the surface, Z along its
  /// normal, X horizontal where possible. While authoring, connect a preview surface.
  /// </summary>
  public class GorillaSurfaceComponent : GH_Component
  {
    public GorillaSurfaceComponent()
      : base("Gorilla Surface", "Surface",
             "Surface input of a Gorilla Block: each block links a surface or polysurface from the Rhino model.\n" +
             "Outputs the surface and its plane (origin in the middle, Z along the surface normal, X horizontal where possible). " +
             "The nickname is the input's name in Gorilla. While authoring, connect a preview surface.",
             GorillaIds.Category, GorillaIds.SubCategory)
    { }

    public override Guid ComponentGuid => GorillaIds.SurfaceComponent;
    public override GH_Exposure Exposure => GH_Exposure.primary;
    protected override System.Drawing.Bitmap Icon => Icons.Surface;

    protected override void RegisterInputParams(GH_InputParamManager pManager)
    {
      int i = pManager.AddBrepParameter("Preview Surface", "S",
        "Surface used while authoring in Grasshopper. Inside a Gorilla Block, the block's linked surface is used instead.",
        GH_ParamAccess.item);
      pManager[i].Optional = true;
    }

    protected override void RegisterOutputParams(GH_OutputParamManager pManager)
    {
      pManager.AddBrepParameter("Surface", "S", "The surface (or polysurface).", GH_ParamAccess.item);
      pManager.AddPlaneParameter("Plane", "P",
        "Plane of the surface: origin in its middle, Z along the normal, X horizontal where possible.",
        GH_ParamAccess.item);
    }

    protected override void SolveInstance(IGH_DataAccess DA)
    {
      Brep brep = null;
      if (!DA.GetData(0, ref brep) || brep == null)
      {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "No surface. Connect a preview surface; Gorilla Blocks supply their own linked surface.");
        return;
      }
      if (!SurfacePlane.TryGet(brep, out Plane plane))
      {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not find a plane for this surface.");
        return;
      }
      Message = brep.Faces.Count == 1 ? (brep.Faces[0].IsPlanar() ? "planar" : "curved") : $"{brep.Faces.Count} faces";
      DA.SetData(0, brep);
      DA.SetData(1, plane);
    }
  }
}
