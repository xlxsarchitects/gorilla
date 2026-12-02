// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;

namespace Gorilla.GH
{
  /// <summary>
  /// Content of a Gorilla Block. Accepts any geometry, including Rhino 8 Model Objects
  /// that carry layer, colour, name, material or user text. Several outputs can be used;
  /// give each a nickname (e.g. "Frame", "Leaf") so they can be configured separately
  /// in Gorilla Settings (switch on/off, override the layer).
  /// </summary>
  public class GorillaOutputComponent : GH_Component
  {
    public GorillaOutputComponent()
      : base("Gorilla Output", "Output",
             "Content of a Gorilla Block. Accepts any geometry, including Model Objects with layer/colour/name attributes. " +
             "Use several and give them nicknames to configure them separately in Gorilla Settings.",
             GorillaIds.Category, GorillaIds.SubCategory)
    { }

    public override Guid ComponentGuid => GorillaIds.OutputComponent;
    public override GH_Exposure Exposure => GH_Exposure.primary;
    protected override System.Drawing.Bitmap Icon => Icons.Output;

    protected override void RegisterInputParams(GH_InputParamManager pManager)
    {
      int i = pManager.AddGenericParameter("Geometry", "G",
        "Geometry or Model Objects that form the block's content.", GH_ParamAccess.tree);
      pManager[i].Optional = true;
    }

    protected override void RegisterOutputParams(GH_OutputParamManager pManager)
    {
      pManager.AddGenericParameter("Geometry", "G", "Pass-through of the input (for previewing).", GH_ParamAccess.tree);
    }

    protected override void SolveInstance(IGH_DataAccess DA)
    {
      if (!DA.GetDataTree(0, out GH_Structure<IGH_Goo> tree) || tree == null)
        tree = new GH_Structure<IGH_Goo>();

      int count = tree.DataCount;
      Message = count == 1 ? "1 item" : $"{count} items";
      if (count == 0)
        AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "No geometry: this output adds nothing to the Gorilla Block.");

      DA.SetDataTree(0, tree);
    }
  }
}
