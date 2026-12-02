// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Inputs that link geometry from the Rhino model (Gorilla Curve, Gorilla Surface):
  /// what can be picked, how it is read and which plane a block on it gets.
  /// </summary>
  internal static class Links
  {
    public static string Noun(InputKind kind) => kind == InputKind.Surface ? "surface" : "curve";

    public static ObjectType Filter(InputKind kind) =>
      kind == InputKind.Surface ? ObjectType.Surface | ObjectType.Brep | ObjectType.Extrusion : ObjectType.Curve;

    /// <summary>Could this model object be linked to an input (used to watch for changes)?</summary>
    public static bool IsLinkable(RhinoObject obj) =>
      obj != null && (obj.ObjectType == ObjectType.Curve || obj.ObjectType == ObjectType.Surface ||
                      obj.ObjectType == ObjectType.Brep || obj.ObjectType == ObjectType.Extrusion);

    /// <summary>The geometry of a linked object as the input expects it (Curve or Brep), a copy.</summary>
    public static GeometryBase Read(GeometryBase geometry, InputKind kind)
    {
      if (geometry == null) return null;
      if (kind == InputKind.Curve) return (geometry as Curve)?.DuplicateCurve();
      if (geometry is Brep b) return b.DuplicateBrep();
      return Brep.TryConvertBrep(geometry);
    }

    public static GeometryBase Read(RhinoObject obj, InputKind kind) => Read(obj?.Geometry, kind);

    public static bool TryPlane(GeometryBase g, double tolerance, out Plane plane)
    {
      plane = Plane.Unset;
      switch (g)
      {
        case Curve c: return CurvePlane.TryGet(c, tolerance, out _, out plane, out _);
        case Brep b: return SurfacePlane.TryGet(b, out plane);
        default: return false;
      }
    }

    /// <summary>Same shape within tolerance (used to recognise a copy made together with its block).</summary>
    public static bool SameShape(GeometryBase a, GeometryBase b, double tol)
    {
      if (a == null || b == null || a.ObjectType != b.ObjectType) return false;
      BoundingBox ba = a.GetBoundingBox(true), bb = b.GetBoundingBox(true);
      if (ba.Min.DistanceTo(bb.Min) > tol || ba.Max.DistanceTo(bb.Max) > tol) return false;
      if (a is Curve ca && b is Curve cb)
        return ca.PointAtStart.DistanceTo(cb.PointAtStart) <= tol &&
               ca.PointAtEnd.DistanceTo(cb.PointAtEnd) <= tol &&
               Math.Abs(ca.GetLength() - cb.GetLength()) <= tol;
      if (a is Brep ra && b is Brep rb)
        return ra.Faces.Count == rb.Faces.Count;
      return true;
    }
  }
}
