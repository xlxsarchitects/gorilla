// Gorilla – test harness, compiled only with -p:GorillaSelfTest=true (never in a release).
// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  public static class SelfTest
  {
    public static string Run(RhinoDoc doc)
    {
      var log = new StringBuilder();
      var made = new List<Guid>();
      var defs = new List<Guid>();
      void Check(bool ok, string what) => log.AppendLine((ok ? "PASS " : "FAIL ") + what);
      try
      {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // 1. Embedded example script, inserted at x=100
        var def = GorillaService.CreateScriptDefinition(doc, "PyTest", PythonHeader.Template);
        GorillaDefinitions.Save(doc, def); defs.Add(def.Id);
        Check(def.Inputs.Count == 4 && def.Outputs.Count == 2, $"script header read: inputs {string.Join(",", def.Inputs.Select(i => i.GhName))}, outputs {string.Join(",", def.Outputs.Select(o => o.Name))}");

        Guid id = GorillaService.Insert(doc, def, Transform.Translation(100, 0, 0), null, null, out string err);
        made.Add(id);
        Check(id != Guid.Empty, $"insert ({sw.ElapsedMilliseconds} ms incl. Python start) {err}");
        Report(doc, id, log, "after insert");
        var bb = Content(doc, id, ObjectType.Brep);
        Check(bb.IsValid && Near(bb.Min, new Point3d(100, 0, 0)) && Near(bb.Max, new Point3d(1000, 60, 2100)), $"panel box 900 x 60 x 2100 at x=100: {bb.Min} .. {bb.Max}");
        Check(Layer(doc, id, ObjectType.Brep) == "Gorilla::Panel", "panel on layer Gorilla::Panel");
        var crvAtt = Atts(doc, id, ObjectType.Curve).FirstOrDefault();
        Check(crvAtt != null && crvAtt.ColorSource == ObjectColorSource.ColorFromObject && crvAtt.ObjectColor.R == 220, "outline has colour (220,40,40)");

        // 2. Change width to 600 (like typing it in Properties)
        sw.Restart();
        Guid widthId = def.Inputs.First(i => i.GhName == "width").Id;
        id = GorillaService.Rebuild(doc, id, (d, b) => b.SetValue(d, widthId, "600"), out err);
        bb = Content(doc, id, ObjectType.Brep);
        Check(id != Guid.Empty && Near(bb.Max, new Point3d(700, 60, 2100)), $"width 600 -> box max {bb.Max} ({sw.ElapsedMilliseconds} ms) {err}");

        // 3. Toggle the outline off
        Guid outlineId = def.Inputs.First(i => i.GhName == "outline").Id;
        id = GorillaService.Rebuild(doc, id, (d, b) => b.SetValue(d, outlineId, "false"), out err);
        Check(Count(doc, id, ObjectType.Curve) == 0 && Count(doc, id, ObjectType.Brep) == 1, $"outline off -> no curve {err}");

        // 4. Output 'panel' switched off in Gorilla Settings
        def = GorillaDefinitions.Find(doc, def.Id);
        def.Outputs.First(o => o.Name == "panel").Enabled = false;
        GorillaDefinitions.Save(doc, def);
        id = GorillaService.Rebuild(doc, id, (d, b) => b.SetValue(d, outlineId, "true"), out err);
        Check(Count(doc, id, ObjectType.Brep) == 0 && Count(doc, id, ObjectType.Curve) == 1, $"panel output off -> only the outline {err}");

        // 5. Curve input: a script that follows a picked polyline
        string curveScript = "#! python3\n# @curve path\n# @number size min=1 max=50 default=10\nimport Rhino.Geometry as rg\nif path:\n    add(path, layer='Gorilla::Path')\n    for i, p in enumerate(path.ToPolyline() if hasattr(path, 'ToPolyline') else []):\n        add(rg.Box(rg.Plane(p, path_plane.ZAxis), rg.Interval(-size/2, size/2), rg.Interval(-size/2, size/2), rg.Interval(0, size)).ToBrep())\n";
        var cdef = GorillaService.CreateScriptDefinition(doc, "PyCurve", curveScript);
        GorillaDefinitions.Save(doc, cdef); defs.Add(cdef.Id);
        Guid pl = doc.Objects.AddPolyline(new[] { new Point3d(0, 500, 0), new Point3d(300, 500, 0), new Point3d(300, 800, 0) });
        made.Add(pl);
        var links = new Dictionary<Guid, Guid> { [cdef.Inputs.First(i => i.GhName == "path").Id] = pl };
        Guid cid = GorillaService.Insert(doc, cdef, Transform.Identity, null, links, out err);
        made.Add(cid);
        Check(cid != Guid.Empty, "curve script inserted " + err);
        var inst = doc.Objects.FindId(cid) as InstanceObject;
        Point3d origin = inst.InstanceXform * Point3d.Origin;
        Check(Near(origin, new Point3d(0, 500, 0)), $"block sits on the curve's plane: origin {origin}");
        var worldCurve = Content(doc, cid, ObjectType.Curve);
        Check(Near(worldCurve.Min, new Point3d(0, 500, 0)) && Near(worldCurve.Max, new Point3d(300, 800, 0)), $"curve comes out where it is in the model: {worldCurve.Min} .. {worldCurve.Max}");
        Check(Count(doc, cid, ObjectType.Brep) == 3, "one box per polyline vertex: " + Count(doc, cid, ObjectType.Brep));

        // 6. A script with an error
        var bad = GorillaService.CreateScriptDefinition(doc, "PyBad", "#! python3\n# @number a default=1\nx = a + undefined_name\n");
        GorillaDefinitions.Save(doc, bad); defs.Add(bad.Id);
        Guid bid = GorillaService.Insert(doc, bad, Transform.Identity, null, null, out err);
        Check(bid == Guid.Empty && err != null && err.Contains("undefined_name") && err.Contains("line 3"), "error reported with the right line: " + err);
      }
      catch (Exception ex) { log.AppendLine("CRASH " + ex); }
      finally
      {
        foreach (Guid g in made)
        {
          var o = doc.Objects.FindId(g);
          int idef = (o as InstanceObject)?.InstanceDefinition.Index ?? -1;
          if (o != null) doc.Objects.Delete(g, true);
          if (idef >= 0) doc.InstanceDefinitions.Delete(idef, true, true);
        }
        foreach (Guid d in defs) GorillaDefinitions.Delete(doc, d);
        foreach (string path in new[] { "Gorilla::Panel", "Gorilla::Lines", "Gorilla::Path", "Gorilla" })
        {
          int li = doc.Layers.FindByFullPath(path, -1);
          if (li >= 0) doc.Layers.Delete(li, true);
        }
        log.AppendLine($"cleaned up: objects left {doc.Objects.Count()}, definitions left {GorillaDefinitions.All(doc).Count}");
      }
      return log.ToString();
    }

    private static IEnumerable<RhinoObject> Parts(RhinoDoc doc, Guid id) =>
      (doc.Objects.FindId(id) as InstanceObject)?.InstanceDefinition.GetObjects() ?? new RhinoObject[0];

    private static IEnumerable<ObjectAttributes> Atts(RhinoDoc doc, Guid id, ObjectType t) =>
      Parts(doc, id).Where(o => o.ObjectType == t).Select(o => o.Attributes);

    private static int Count(RhinoDoc doc, Guid id, ObjectType t) => Parts(doc, id).Count(o => o.ObjectType == t);

    private static string Layer(RhinoDoc doc, Guid id, ObjectType t)
    {
      var a = Atts(doc, id, t).FirstOrDefault();
      return a == null ? null : doc.Layers[a.LayerIndex].FullPath;
    }

    /// <summary>World bounding box of the block's parts of one type.</summary>
    private static BoundingBox Content(RhinoDoc doc, Guid id, ObjectType t)
    {
      var inst = doc.Objects.FindId(id) as InstanceObject;
      var bb = BoundingBox.Empty;
      if (inst == null) return bb;
      foreach (var o in Parts(doc, id).Where(o => o.ObjectType == t))
      {
        var g = o.Geometry.Duplicate();
        g.Transform(inst.InstanceXform);
        bb.Union(g.GetBoundingBox(true));
      }
      return bb;
    }

    private static void Report(RhinoDoc doc, Guid id, StringBuilder log, string when) =>
      log.AppendLine($"     {when}: " + string.Join(", ", Parts(doc, id).GroupBy(o => o.ObjectType).Select(g => $"{g.Count()} {g.Key}")));

    private static bool Near(Point3d a, Point3d b) => a.DistanceTo(b) < 1e-6;
  }
}
