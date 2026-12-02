// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Plane of a surface for Gorilla Surface inputs (used by Grasshopper and by Rhino for
  /// placing blocks, so both agree).
  ///  - Origin: the point on the surface closest to its area centroid (the middle of the surface).
  ///  - Z: the surface normal there (its own direction is kept, so a panel's front stays its front).
  ///  - X: horizontal where possible (handy for facades and walls); on a level surface it
  ///    follows the surface's U direction.
  /// Works for single surfaces, trimmed surfaces and polysurfaces.
  /// </summary>
  internal static class SurfacePlane
  {
    public static bool TryGet(Brep brep, out Plane plane)
    {
      plane = Plane.Unset;
      if (brep == null || !brep.IsValid || brep.Faces.Count == 0) return false;

      Point3d centre;
      using (var amp = AreaMassProperties.Compute(brep))
        centre = amp?.Centroid ?? brep.GetBoundingBox(true).Center;

      if (!brep.ClosestPoint(centre, out Point3d origin, out ComponentIndex ci, out double s, out double t,
                             double.MaxValue, out Vector3d normal) || !normal.Unitize())
      {
        // Fallback: middle of the first face.
        var f = brep.Faces[0];
        double u = f.Domain(0).Mid, v = f.Domain(1).Mid;
        origin = f.PointAt(u, v);
        normal = f.NormalAt(u, v);
        if (f.OrientationIsReversed) normal = -normal;
        if (!normal.Unitize()) return false;
        ci = new ComponentIndex(ComponentIndexType.BrepFace, 0);
        s = u; t = v;
      }

      Vector3d x = Vector3d.CrossProduct(Vector3d.ZAxis, normal);
      if (x.Length < 1e-6)
      {
        // Level surface: use the U direction of the face.
        int faceIndex = ci.ComponentIndexType == ComponentIndexType.BrepFace ? ci.Index : 0;
        var face = brep.Faces[faceIndex];
        double u = ci.ComponentIndexType == ComponentIndexType.BrepFace ? s : face.Domain(0).Mid;
        double v = ci.ComponentIndexType == ComponentIndexType.BrepFace ? t : face.Domain(1).Mid;
        x = face.FrameAt(u, v, out Plane frame) ? frame.XAxis : Vector3d.XAxis;
        x -= (x * normal) * normal;
        if (!x.Unitize()) x = Math.Abs(normal * Vector3d.XAxis) < 0.9 ? Vector3d.XAxis : Vector3d.YAxis;
        x -= (x * normal) * normal;
      }
      if (!x.Unitize()) return false;

      plane = new Plane(origin, x, Vector3d.CrossProduct(normal, x));
      return plane.IsValid;
    }
  }
}
