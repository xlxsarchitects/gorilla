// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace Gorilla
{
  /// <summary>
  /// Identifiers shared by Gorilla.rhp and GorillaGH.gha. The Rhino side finds the
  /// Gorilla components inside a .gh file by these component GUIDs, so they must never
  /// change (they are the same as in 0.1, so existing definitions keep working).
  /// </summary>
  internal static class GorillaIds
  {
    /// <summary>Component GUID of "Gorilla Plane".</summary>
    public static readonly Guid PlaneComponent = new Guid("c817c2d8-f6ae-4a13-943b-241dd3ec7b78");

    /// <summary>Component GUID of "Gorilla Output".</summary>
    public static readonly Guid OutputComponent = new Guid("fa770225-8b71-4e59-b931-80793672d6d6");

    /// <summary>Component GUID of "Gorilla Curve" (a curve picked in Rhino per block).</summary>
    public static readonly Guid CurveComponent = new Guid("5b0e6f1c-3a2d-4e77-9c1b-7d4f2a9e8c31");

    /// <summary>Component GUID of "Gorilla Surface" (a surface picked in Rhino per block).</summary>
    public static readonly Guid SurfaceComponent = new Guid("9d3a51e7-6c84-4f0b-a2e5-3b17c8d94f60");

    /// <summary>Grasshopper inputs whose nickname starts with this prefix start out hidden.</summary>
    public const string HiddenPrefix = "_";

    public const string Category = "Gorilla";
    public const string SubCategory = "Gorilla Block";
  }
}
