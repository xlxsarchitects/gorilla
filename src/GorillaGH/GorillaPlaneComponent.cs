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
  /// The plane of a Gorilla Block.
  ///
  /// While authoring it outputs the (optional) preview plane, World XY by default.
  /// When Gorilla runs the definition for a block it replaces that input with:
  ///  - World XY, when the block's Gorilla Settings use "Block plane"
  ///    (geometry is generated at the origin and placed by the block), or
  ///  - the block's actual plane in the model, when they use "World plane"
  ///    (geometry is generated in place).
  /// </summary>
  public class GorillaPlaneComponent : GH_Component
  {
    public GorillaPlaneComponent()
      : base("Gorilla Plane", "Plane",
             "Plane of the Gorilla Block.\n" +
             "In Grasshopper it outputs the preview plane (World XY by default). " +
             "Inside a Gorilla Block, Gorilla feeds in World XY (Block plane mode) or the block's own plane (World plane mode).",
             GorillaIds.Category, GorillaIds.SubCategory)
    { }

    public override Guid ComponentGuid => GorillaIds.PlaneComponent;
    public override GH_Exposure Exposure => GH_Exposure.primary;
    protected override System.Drawing.Bitmap Icon => Icons.Plane;

    protected override void RegisterInputParams(GH_InputParamManager pManager)
    {
      int i = pManager.AddPlaneParameter("Preview Plane", "P",
        "Plane used while authoring in Grasshopper. Gorilla overrides it when it runs a Gorilla Block.",
        GH_ParamAccess.item, Plane.WorldXY);
      pManager[i].Optional = true;
    }

    protected override void RegisterOutputParams(GH_OutputParamManager pManager)
    {
      pManager.AddPlaneParameter("Plane", "P", "Plane of the Gorilla Block.", GH_ParamAccess.item);
    }

    protected override void SolveInstance(IGH_DataAccess DA)
    {
      if (Params.Input[0].SourceCount > 0)
        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
          "Wires into this input are ignored inside a Gorilla Block.");

      Plane plane = Plane.WorldXY;
      DA.GetData(0, ref plane);
      DA.SetData(0, plane);
    }
  }
}
