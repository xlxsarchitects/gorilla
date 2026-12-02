// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Drawing;
using Grasshopper;
using Grasshopper.Kernel;

namespace Gorilla.GH
{
  internal static class Icons
  {
    public static Bitmap Load(string name)
    {
      var stream = typeof(Icons).Assembly.GetManifestResourceStream("Gorilla.GH." + name);
      return stream == null ? null : new Bitmap(stream);
    }

    public static readonly Bitmap Gorilla = Load("gorilla24.png");
    public static readonly Bitmap Plane = Load("plane24.png");
    public static readonly Bitmap Output = Load("output24.png");
    public static readonly Bitmap Curve = Load("curve24.png");
    public static readonly Bitmap Surface = Load("surface24.png");
  }

  public class GorillaInfo : GH_AssemblyInfo
  {
    public override string Name => "Gorilla";
    public override Bitmap Icon => Icons.Gorilla;
    public override string Description =>
      "Components for authoring Gorilla Blocks: Gorilla Plane (input) and Gorilla Output (output).";
    public override Guid Id => new Guid("8e4ab459-dd2b-405a-b00f-89719175a906");
    public override string AuthorName => "Gorilla";
    public override string AuthorContact => "Licensed under the Mozilla Public License 2.0 (MPL-2.0)";
    public override string Version => "1.0.0";
  }

  /// <summary>Gives the Gorilla tab its icon.</summary>
  public class GorillaPriority : GH_AssemblyPriority
  {
    public override GH_LoadingInstruction PriorityLoad()
    {
      if (Icons.Gorilla != null) Instances.ComponentServer.AddCategoryIcon(GorillaIds.Category, Icons.Gorilla);
      Instances.ComponentServer.AddCategorySymbolName(GorillaIds.Category, 'G');
      return GH_LoadingInstruction.Proceed;
    }
  }
}
