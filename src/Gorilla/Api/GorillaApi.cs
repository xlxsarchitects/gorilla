// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// Gorilla for scripts and AI agents: everything the Gorilla Settings window, GorillaInsert and the
  /// Properties page do, as JSON in / JSON out. Every call returns {"ok": true, …} or
  /// {"ok": false, "error": "…", "errors": [ … ]}. Each change is one undo step.
  ///
  /// From Rhino Python 3:
  /// <code>
  /// import clr; clr.AddReference("Gorilla")
  /// from Gorilla import GorillaApi
  /// print(GorillaApi.Run("describe", "{}"))
  /// </code>
  /// From the command line (or an MCP "run command" tool): <c>-GorillaApi insert {'definition':'Door'}</c>
  /// Actions: help, describe, define, configure, insert, edit, update. See <see cref="Help"/>.
  /// </summary>
  public static class GorillaApi
  {
    public const string Version = "1";

    /// <summary>Runs one action with a JSON request on the active document.</summary>
    public static string Run(string action, string json) => Run(RhinoDoc.ActiveDoc, action, json);

    public static string Run(RhinoDoc doc, string action, string json)
    {
      if (doc == null) return Fail("No Rhino document is open.");
      Dictionary<string, object> req;
      try { req = MiniJson.ParseObject(json); }
      catch (FormatException ex) { return Fail("The request is not valid JSON: " + ex.Message); }

      try
      {
        switch ((action ?? "").Trim().ToLowerInvariant())
        {
          case "help": return Help();
          case "describe": return Describe(doc, req);
          case "define": return Undoable(doc, "Gorilla define", () => Define(doc, req));
          case "configure": return Undoable(doc, "Gorilla configure", () => Configure(doc, req));
          case "insert": return Undoable(doc, "Gorilla insert", () => Insert(doc, req));
          case "edit": return Undoable(doc, "Gorilla edit", () => Edit(doc, req));
          case "update": return Undoable(doc, "Gorilla update", () => Update(doc, req));
          default: return Fail($"Unknown action '{action}'. Actions: help, describe, define, configure, insert, edit, update.");
        }
      }
      catch (Exception ex) { return Fail($"{action} failed: {ex.Message}"); }
    }

    // Typed shortcuts, same as Run(action, json).
    public static string Help() => Ok(new Dictionary<string, object> { ["help"] = HelpText });
    public static string Describe(string json = "{}") => Run("describe", json);
    public static string Define(string json) => Run("define", json);
    public static string Configure(string json) => Run("configure", json);
    public static string Insert(string json) => Run("insert", json);
    public static string Edit(string json) => Run("edit", json);
    public static string Update(string json = "{}") => Run("update", json);

    // --- describe -----------------------------------------------------------------------

    private static string Describe(RhinoDoc doc, Dictionary<string, object> req)
    {
      var defs = GorillaDefinitions.All(doc);
      string only = ApiModel.Str(req, "definition");
      if (only != null) defs = defs.Where(d => Matches(d, only)).ToList();
      bool withBlocks = !(req.TryGetValue("blocks", out object b) && b is bool wb && !wb);
      bool withScript = req.TryGetValue("script", out object sc) && sc is bool ws && ws;

      var result = new Dictionary<string, object>
      {
        ["apiVersion"] = Version,
        ["document"] = doc.Name,
        ["units"] = doc.ModelUnitSystem.ToString(),
        ["definitions"] = defs.Select(d =>
        {
          var dd = ApiModel.Describe(d);
          if (withScript && d.IsPython) dd["script"] = d.GetScriptText(doc, out _);
          return (object)dd;
        }).ToList(),
      };
      if (withBlocks)
        result["blocks"] = GorillaService.AllBlocks(doc)
          .Select(o => DescribeBlock(doc, o as InstanceObject))
          .Where(x => x != null && (only == null || Equals(x["definition"], defs.FirstOrDefault()?.Name)))
          .Cast<object>().ToList();
      return Ok(result);
    }

    private static Dictionary<string, object> DescribeBlock(RhinoDoc doc, InstanceObject inst)
    {
      var data = GorillaBlockData.Read(inst);
      var def = GorillaDefinitions.Find(doc, data?.DefinitionId ?? Guid.Empty);
      if (def == null) return null;
      var values = data.Resolve(def);
      var plane = Plane.WorldXY;
      plane.Transform(inst.InstanceXform);
      return new Dictionary<string, object>
      {
        ["id"] = inst.Id,
        ["definition"] = def.Name,
        ["preset"] = data.Preset,
        ["values"] = def.Inputs.Where(i => !i.IsLinked).ToDictionary(i => i.GhName, i => ApiModel.ToJsonValue(i, values[i.Id])),
        ["links"] = def.Inputs.Where(i => i.IsLinked).ToDictionary(i => i.GhName, i =>
        {
          object id = ApiModel.ToJsonValue(i, values[i.Id]);
          return id != null && doc.Objects.FindId(new Guid((string)id)) == null ? (object)("deleted:" + id) : id;
        }),
        ["origin"] = Vec(plane.Origin),
        ["xaxis"] = Vec(plane.XAxis),
        ["yaxis"] = Vec(plane.YAxis),
        ["layer"] = doc.Layers[inst.Attributes.LayerIndex].FullPath,
      };
    }

    // --- define -------------------------------------------------------------------------

    private static string Define(RhinoDoc doc, Dictionary<string, object> req)
    {
      string name = ApiModel.Str(req, "name");
      string file = ApiModel.Str(req, "file");
      string script = ApiModel.Str(req, "script");
      if ((file == null) == (script == null)) return Fail("define needs either \"file\" (a .gh or .py path) or \"script\" (Python code).");
      if (name != null && GorillaDefinitions.All(doc).Any(d => Matches(d, name)))
        return Fail($"A definition '{name}' already exists. Use configure to change it.");

      GorillaDefinition def;
      string error = null;
      if (file != null)
      {
        if (!File.Exists(file)) return Fail($"File not found: {file}");
        def = GorillaService.CreateDefinition(doc, file, out error);
        if (def == null) return Fail(error);
        if (name != null) def.Name = GorillaDefinitions.UniqueName(doc, name, def.Id);
      }
      else
      {
        def = GorillaService.CreateScriptDefinition(doc, name ?? "Python block", script);
        GorillaService.SyncWithGrasshopper(doc, def, out error); // error = header warnings
      }

      var notes = new List<string>();
      if (error != null) notes.AddRange(error.Split('\n'));
      var errors = new List<string>();
      ApiModel.ApplyConfig(def, req, errors, notes);
      if (errors.Count > 0) return Fail("The definition was not created.", errors);
      def.Normalize();
      GorillaDefinitions.Save(doc, def);
      return Ok(new Dictionary<string, object> { ["definition"] = ApiModel.Describe(def) }, notes);
    }

    // --- configure ----------------------------------------------------------------------

    private static string Configure(RhinoDoc doc, Dictionary<string, object> req)
    {
      var def = FindDefinition(doc, req, out string err);
      if (def == null) return Fail(err);
      def = def.Clone();
      var errors = new List<string>();
      var notes = new List<string>();

      // Source changes first: the inputs come from the source.
      string file = ApiModel.Str(req, "file");
      string script = ApiModel.Str(req, "script");
      if (file != null && script != null) return Fail("Give \"file\" or \"script\", not both.");
      if (file != null)
      {
        if (!File.Exists(file)) return Fail($"File not found: {file}");
        def.SourceKindName = GorillaDefinition.IsPythonFile(file) ? "Python" : "Grasshopper";
        def.SetGhPath(file, doc);
      }
      if (script != null)
      {
        if (def.IsPython && !def.IsEmbeddedScript && !(req.TryGetValue("embed", out object em) && em is bool e && e))
          return Fail($"'{def.Name}' runs the file {def.GhPath}. Edit that file, or add \"embed\": true to store this script in the .3dm instead.");
        def.SourceKindName = "Python";
        def.ScriptCode = script;
        def.GhPath = null;
        def.GhRelativePath = null;
      }
      if (file != null || script != null || (req.TryGetValue("reload", out object rl) && rl is bool r && r))
      {
        if (!GorillaService.SyncWithGrasshopper(doc, def, out string warn)) return Fail(warn);
        if (warn != null) notes.AddRange(warn.Split('\n'));
      }

      ApiModel.ApplyConfig(def, req, errors, notes);
      if (errors.Count > 0) return Fail("Nothing was changed.", errors);
      def.Normalize();
      GorillaDefinitions.Save(doc, def);

      var (ok, failed) = GorillaService.RebuildAll(doc, def.Id);
      if (failed > 0) notes.Add($"{failed} block(s) failed to update; see the command line.");
      return Ok(new Dictionary<string, object> { ["definition"] = ApiModel.Describe(def), ["blocksUpdated"] = ok }, notes);
    }

    // --- insert -------------------------------------------------------------------------

    private static string Insert(RhinoDoc doc, Dictionary<string, object> req)
    {
      var def = FindDefinition(doc, req, out string err);
      if (def == null) return Fail(err);
      var errors = new List<string>();
      var notes = new List<string>();

      // Placement: "plane": {"origin","xaxis","yaxis"} or "origin" (+ "xaxis"); linked geometry places it otherwise.
      Plane plane = Plane.WorldXY;
      object planeObj = req.TryGetValue("plane", out object p) ? p : null;
      var pd = planeObj as Dictionary<string, object> ?? req;
      if (pd.TryGetValue("origin", out object o))
      {
        if (ApiModel.TryVector(o, out double x, out double y, out double z)) plane.Origin = new Point3d(x, y, z);
        else errors.Add("origin must be [x, y, z].");
      }
      if (pd.TryGetValue("xaxis", out object xa))
      {
        Vector3d yv = pd.TryGetValue("yaxis", out object ya) && ApiModel.TryVector(ya, out double yx, out double yy, out double yz) ? new Vector3d(yx, yy, yz) : Vector3d.Unset;
        if (ApiModel.TryVector(xa, out double ax, out double ay, out double az))
        {
          var xv = new Vector3d(ax, ay, az);
          if (!yv.IsValid) yv = Vector3d.CrossProduct(Vector3d.ZAxis, xv);
          var np = new Plane(plane.Origin, xv, yv);
          if (np.IsValid) plane = np; else errors.Add("xaxis/yaxis do not form a plane.");
        }
        else errors.Add("xaxis must be [x, y, z].");
      }

      string preset = ApiModel.Str(req, "preset");
      if (preset != null && def.Preset(preset) == null) errors.Add($"No preset '{preset}'. Presets: {string.Join(", ", def.Presets.Select(x => x.Name))}.");

      var values = ReadValues(def, req, errors, notes);
      var links = ReadLinks(doc, def, req, errors);
      if (errors.Count > 0) return Fail("Nothing was inserted.", errors);

      // Several objects for one linked input ("links": {"path": [id, id, …]}): one block each.
      var multi = links.FirstOrDefault(kv => kv.Value.Count > 1);
      var placed = new List<object>();
      int count = multi.Value?.Count ?? 1;
      for (int n = 0; n < count; n++)
      {
        var linkOne = links.ToDictionary(kv => kv.Key, kv => kv.Value[Math.Min(n, kv.Value.Count - 1)]);
        Guid id = GorillaService.Insert(doc, def, Transform.PlaneToPlane(Plane.WorldXY, plane), def.Preset(preset)?.Name, linkOne, values, out string error);
        if (id == Guid.Empty) return Fail(error, errors, placed.Count > 0 ? new Dictionary<string, object> { ["inserted"] = placed } : null);
        placed.Add(DescribeBlock(doc, doc.Objects.FindId(id) as InstanceObject));
      }
      doc.Views.Redraw();
      return Ok(new Dictionary<string, object> { ["inserted"] = placed }, notes);
    }

    // --- edit ---------------------------------------------------------------------------

    private static string Edit(RhinoDoc doc, Dictionary<string, object> req)
    {
      var ids = ReadBlockIds(req, out string err);
      if (ids == null) return Fail(err);
      var results = new List<object>();
      var notes = new List<string>();
      foreach (Guid id in ids)
      {
        if (!(doc.Objects.FindId(id) is InstanceObject inst) || !GorillaBlockData.IsGorilla(inst)) return Fail($"No Gorilla Block {id}.");
        var def = GorillaDefinitions.ForBlock(doc, GorillaBlockData.Read(inst));
        if (def == null) return Fail($"The settings of block {id} are missing.");

        var errors = new List<string>();
        string preset = ApiModel.Str(req, "preset");
        bool custom = preset != null && string.Equals(preset, "custom", StringComparison.OrdinalIgnoreCase);
        if (preset != null && !custom && def.Preset(preset) == null) errors.Add($"No preset '{preset}'. Presets: {string.Join(", ", def.Presets.Select(x => x.Name))}, or \"custom\".");
        var values = ReadValues(def, req, errors, notes);
        var links = ReadLinks(doc, def, req, errors);
        if (errors.Count > 0) return Fail("Nothing was changed.", errors);

        Guid result = GorillaService.Rebuild(doc, id, (d, b) =>
        {
          if (preset != null) b.SetPreset(d, custom ? null : preset);
          foreach (var kv in values) b.SetValue(d, kv.Key, kv.Value);
          foreach (var kv in links)
          {
            b.Values[kv.Key] = kv.Value[0] == Guid.Empty ? string.Empty : kv.Value[0].ToString();
            if (kv.Value[0] == Guid.Empty) b.LinkedShapes.Remove(kv.Key);
          }
        }, out string error);
        if (result == Guid.Empty) return Fail(error);
        results.Add(DescribeBlock(doc, doc.Objects.FindId(result) as InstanceObject));
      }
      doc.Views.Redraw();
      return Ok(new Dictionary<string, object> { ["blocks"] = results }, notes);
    }

    // --- update -------------------------------------------------------------------------

    private static string Update(RhinoDoc doc, Dictionary<string, object> req)
    {
      List<Guid> ids;
      if (req.ContainsKey("block") || req.ContainsKey("blocks"))
      {
        ids = ReadBlockIds(req, out string err);
        if (ids == null) return Fail(err);
      }
      else
      {
        string only = ApiModel.Str(req, "definition");
        var defIds = only == null ? null : GorillaDefinitions.All(doc).Where(d => Matches(d, only)).Select(d => d.Id).ToList();
        if (defIds != null && defIds.Count == 0) return Fail($"No definition '{only}'.");
        ids = GorillaService.AllBlocks(doc)
          .Where(o => defIds == null || defIds.Contains(GorillaBlockData.Read(o).DefinitionId))
          .Select(o => o.Id).ToList();
      }
      GhDefinitionCache.Clear();
      var failed = new List<string>();
      int ok = 0;
      foreach (Guid id in ids)
      {
        if (GorillaService.Rebuild(doc, id, null, out string error) != Guid.Empty) ok++;
        else failed.Add($"{id}: {error}");
      }
      doc.Views.Redraw();
      return failed.Count == 0
        ? Ok(new Dictionary<string, object> { ["updated"] = ok })
        : Fail($"{failed.Count} of {ids.Count} block(s) failed to update.", failed, new Dictionary<string, object> { ["updated"] = ok });
    }

    // --- request helpers ----------------------------------------------------------------

    private static Dictionary<Guid, string> ReadValues(GorillaDefinition def, Dictionary<string, object> req, List<string> errors, List<string> notes)
    {
      var result = new Dictionary<Guid, string>();
      if (!req.TryGetValue("values", out object v) || v == null) return result;
      if (!(v is Dictionary<string, object> values)) { errors.Add("values must be an object: {\"input\": value}."); return result; }
      foreach (var kv in values)
      {
        var input = ApiModel.FindInput(def, kv.Key);
        if (input == null) { errors.Add($"No input '{kv.Key}'. Inputs: {string.Join(", ", def.Inputs.Select(i => i.GhName))}."); continue; }
        if (input.IsLinked) { errors.Add($"'{kv.Key}' is a {ApiModel.KindName(input)} input: put it in \"links\"."); continue; }
        if (!input.Visible) notes.Add($"'{kv.Key}' is hidden in Gorilla Settings, so its default is used.");
        string stored = ApiModel.FromJsonValue(input, kv.Value, out string err);
        if (stored == null) { errors.Add(err); continue; }
        if (err != null) notes.Add(err);
        result[input.Id] = stored;
      }
      return result;
    }

    private static Dictionary<Guid, List<Guid>> ReadLinks(RhinoDoc doc, GorillaDefinition def, Dictionary<string, object> req, List<string> errors)
    {
      var result = new Dictionary<Guid, List<Guid>>();
      if (!req.TryGetValue("links", out object l) || l == null) return result;
      if (!(l is Dictionary<string, object> links)) { errors.Add("links must be an object: {\"input\": \"object id\"}."); return result; }
      foreach (var kv in links)
      {
        var input = ApiModel.FindInput(def, kv.Key);
        if (input == null || !input.IsLinked) { errors.Add($"No curve/surface input '{kv.Key}'. Linked inputs: {string.Join(", ", def.Inputs.Where(i => i.IsLinked).Select(i => i.GhName))}."); continue; }
        var items = kv.Value is IList list && !(kv.Value is string) ? list.Cast<object>().ToList() : new List<object> { kv.Value };
        var ids = new List<Guid>();
        foreach (object item in items)
        {
          if (item == null) { ids.Add(Guid.Empty); continue; }
          if (!(item is string s) || !Guid.TryParse(s, out Guid id)) { errors.Add($"links.{kv.Key}: '{item}' is not an object id."); continue; }
          var obj = doc.Objects.FindId(id);
          if (obj == null) { errors.Add($"links.{kv.Key}: no object {id} in the model."); continue; }
          if (Links.Read(obj, input.Kind) == null) { errors.Add($"links.{kv.Key}: {id} is a {obj.ObjectType}, not a {Links.Noun(input.Kind)}."); continue; }
          ids.Add(id);
        }
        if (ids.Count > 0) result[input.Id] = ids;
      }
      return result;
    }

    private static List<Guid> ReadBlockIds(Dictionary<string, object> req, out string error)
    {
      error = null;
      var raw = new List<object>();
      if (req.TryGetValue("block", out object b)) raw.Add(b);
      if (req.TryGetValue("blocks", out object bs) && bs is IList list) raw.AddRange(list.Cast<object>());
      var ids = new List<Guid>();
      foreach (object o in raw)
      {
        if (o is string s && Guid.TryParse(s, out Guid id)) ids.Add(id);
        else { error = $"'{o}' is not a block id (use describe to list blocks)."; return null; }
      }
      if (ids.Count == 0) { error = "Give \"block\": \"<id>\" or \"blocks\": [ … ] (use describe to list blocks)."; return null; }
      return ids;
    }

    private static GorillaDefinition FindDefinition(RhinoDoc doc, Dictionary<string, object> req, out string error)
    {
      error = null;
      string key = ApiModel.Str(req, "definition");
      var all = GorillaDefinitions.All(doc);
      if (key == null) { error = $"Give \"definition\": the name or id. Definitions: {string.Join(", ", all.Select(d => d.Name))}."; return null; }
      var def = all.FirstOrDefault(d => Matches(d, key));
      if (def == null) error = $"No definition '{key}'. Definitions: {string.Join(", ", all.Select(d => d.Name))}.";
      return def;
    }

    private static bool Matches(GorillaDefinition d, string key) =>
      string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase) || d.Id.ToString() == key;

    private static string Undoable(RhinoDoc doc, string name, Func<string> action)
    {
      uint undo = doc.UndoRecordingIsActive ? 0 : doc.BeginUndoRecord(name);
      try { return action(); }
      finally { if (undo != 0) doc.EndUndoRecord(undo); }
    }

    private static List<double> Vec(Point3d p) => new List<double> { p.X, p.Y, p.Z };
    private static List<double> Vec(Vector3d v) => new List<double> { v.X, v.Y, v.Z };

    private static string Ok(Dictionary<string, object> fields, List<string> notes = null)
    {
      var r = new Dictionary<string, object> { ["ok"] = true };
      foreach (var kv in fields) r[kv.Key] = kv.Value;
      if (notes != null && notes.Count > 0) r["notes"] = notes.Distinct().ToList();
      return MiniJson.Write(r);
    }

    private static string Fail(string error, List<string> errors = null, Dictionary<string, object> extra = null)
    {
      var r = new Dictionary<string, object> { ["ok"] = false, ["error"] = error };
      if (errors != null && errors.Count > 0) r["errors"] = errors;
      if (extra != null) foreach (var kv in extra) r[kv.Key] = kv.Value;
      return MiniJson.Write(r);
    }

    private const string HelpText =
@"Gorilla API: JSON in, JSON out. Every reply has ""ok""; on failure ""error"" and ""errors"". Inputs/outputs are addressed by their source name (slider nickname or script variable).
describe  {""definition"": name?, ""blocks"": true, ""script"": false}  -> definitions (inputs with kind/min/max/items/default, outputs, presets) and blocks (id, values, links, origin).
define    {""name"", ""file"": "".gh/.py path"" | ""script"": ""python code"", ""planeMode"": ""Block""|""World"", + any configure fields}
configure {""definition"", ""name""?, ""planeMode""?, ""script""? (+ ""embed"": true to replace a linked file), ""file""?, ""reload""?,
           ""inputs"": {""width"": {""label"", ""visible"", ""default"", ""inPresets""}}, ""order"": [names],
           ""outputs"": {""frame"": {""enabled"", ""layer""}}, ""presets"": {""930 x 2315"": {""width"": 930, ""height"": 2315}, ""Old"": null}, ""replacePresets""?}
          Updates every block of the definition.
insert    {""definition"", ""origin"": [x,y,z]?, ""xaxis""?, ""yaxis""? | ""plane"": {…}, ""preset""?, ""values"": {""width"": 900}, ""links"": {""path"": ""<curve id>"" | [ids]}}
          A list of ids for one linked input inserts one block per object. Linked geometry places the block on its plane.
edit      {""block"": id | ""blocks"": [ids], ""preset"": name | ""custom"", ""values"": {…}, ""links"": {""path"": id | null}}
update    {""blocks""? | ""definition""?}   (all blocks when empty) - re-runs after the .gh/.py changed.
Python script header: # @number name min= max= default= decimals= label= | @integer/@even/@odd | @list name items=""A|B"" | @toggle | @curve | @surface | @output name.
Script variables: each input name, plane, <curve>_plane, add(geometry, layer=, name=, color=(r,g,b), output=).
From the command line use single quotes: -GorillaApi insert {'definition':'Door','values':{'width':900}}";
  }
}
