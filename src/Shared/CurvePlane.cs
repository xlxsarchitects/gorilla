// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Plane of a curve for Gorilla Curve inputs (used by Grasshopper and by Rhino for
  /// placing blocks, so both agree).
  ///  - Planar curve: its own plane.
  ///  - Not planar: the best-fit plane, and the curve is projected onto it.
  /// The origin is the curve's start point, X follows the start direction and Z points
  /// up (towards world +Z) where possible, so e.g. a door outline gives a usable plane.
  /// </summary>
  internal static class CurvePlane
  {
    public static bool TryGet(Curve curve, double tolerance, out Curve planar, out Plane plane, out double deviation)
    {
      planar = null;
      plane = Plane.Unset;
      deviation = 0;
      if (curve == null || !curve.IsValid) return false;
      if (tolerance <= 0) tolerance = 0.001;

      Plane basis;
      if (curve.TryGetPlane(out basis, tolerance))
      {
        planar = curve.DuplicateCurve();
      }
      else
      {
        var pts = new List<Point3d>();
        if (curve.TryGetPolyline(out Polyline pl)) pts.AddRange(pl);
        else
        {
          var nurbs = curve.ToNurbsCurve();
          if (nurbs != null) foreach (var cp in nurbs.Points) pts.Add(cp.Location);
          var t = curve.DivideByCount(64, true);
          if (t != null) foreach (double ti in t) pts.Add(curve.PointAt(ti));
        }
        if (pts.Count < 3 || Plane.FitPlaneToPoints(pts, out basis, out deviation) != PlaneFitResult.Success)
        {
          // A straight line has no plane of its own: use the one through the line and world Z (or X).
          Vector3d dir = curve.PointAtEnd - curve.PointAtStart;
          if (!dir.Unitize()) return false;
          Vector3d other = Math.Abs(dir * Vector3d.ZAxis) > 0.99 ? Vector3d.XAxis : Vector3d.ZAxis;
          basis = new Plane(curve.PointAtStart, dir, Vector3d.CrossProduct(Vector3d.CrossProduct(dir, other), dir));
          if (!basis.IsValid) return false;
          planar = curve.DuplicateCurve();
        }
        else
        {
          planar = Curve.ProjectToPlane(curve, basis) ?? curve.DuplicateCurve();
        }
      }

      // Orient: origin at the start, X along the start tangent, Z up where possible.
      Vector3d z = basis.ZAxis;
      if (z * Vector3d.ZAxis < -1e-9 || (Math.Abs(z * Vector3d.ZAxis) < 1e-9 && z * Vector3d.YAxis < 0)) z = -z;
      Point3d origin = basis.ClosestPoint(planar.PointAtStart);
      Vector3d x = planar.TangentAtStart;
      x -= (x * z) * z;
      if (!x.Unitize())
      {
        x = basis.XAxis;
        x -= (x * z) * z;
        x.Unitize();
      }
      plane = new Plane(origin, x, Vector3d.CrossProduct(z, x));
      return plane.IsValid;
    }
  }
}
