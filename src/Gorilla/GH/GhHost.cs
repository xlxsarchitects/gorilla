// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Rhino;
using Rhino.PlugIns;

namespace Gorilla
{
  /// <summary>
  /// Loads Grasshopper (and with it every installed .gha) before any Grasshopper type
  /// is touched. Must not reference Grasshopper types in signatures or fields.
  /// </summary>
  internal static class GhHost
  {
    private static readonly Guid GrasshopperPlugInId = new Guid("B45A29B1-4343-4035-989E-044E8580D9CF");

    public static bool Ensure(out string error)
    {
      error = null;
      try
      {
        if (!PlugIn.LoadPlugIn(GrasshopperPlugInId))
        {
          error = "Grasshopper could not be loaded.";
          return false;
        }
        LoadEditorCore();
        return true;
      }
      catch (Exception ex)
      {
        error = "Grasshopper could not be loaded: " + ex.Message;
        return false;
      }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LoadEditorCore()
    {
      if (RhinoApp.GetPlugInObject("Grasshopper") is Grasshopper.Plugin.GH_RhinoScriptInterface gh)
      {
        if (!gh.IsEditorLoaded()) gh.LoadEditor();
      }
    }
  }

  /// <summary>Opened .gh files, keyed by path. Typed as object so clearing never loads Grasshopper.</summary>
  internal static class GhDefinitionCache
  {
    internal static readonly Dictionary<string, object> Items =
      new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    public static void Clear() => Items.Clear();
  }
}
