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
using System.Globalization;
using System.Linq;

namespace Gorilla
{
  /// <summary>
  /// The document-independent part of the Gorilla API: describing definitions as JSON-ready
  /// dictionaries, converting JSON values to stored input values, and applying a "configure"
  /// request (what the Gorilla Settings window does) to a definition.
  /// Inputs and outputs are addressed by their name in the source (slider nickname / script name),
  /// so an agent never needs ids.
  /// </summary>
  internal static class ApiModel
  {
    public static string KindName(InputSetting i)
    {
      switch (i.Kind)
      {
        case InputKind.Number: return i.NumberType == NumberType.Float ? "number" : i.NumberType.ToString().ToLowerInvariant();
        case InputKind.List: return "list";
        case InputKind.Toggle: return "toggle";
        case InputKind.Curve: return "curve";
        default: return "surface";
      }
    }

    /// <summary>Stored value → JSON value (number, string, bool, or object id / null for links).</summary>
    public static object ToJsonValue(InputSetting input, string stored)
    {
      switch (input.Kind)
      {
        case InputKind.Number: return input.ToNumber(stored);
        case InputKind.Toggle: return input.ToBool(stored);
        case InputKind.List: return input.Normalize(stored);
        default:
          string id = input.Normalize(stored);
          return string.IsNullOrEmpty(id) ? null : id;
      }
    }

    /// <summary>JSON value → stored value, or null with an error when it does not fit the input.</summary>
    public static string FromJsonValue(InputSetting input, object value, out string error)
    {
      error = null;
      switch (input.Kind)
      {
        case InputKind.Number:
        {
          double d;
          if (value is double dv) d = dv;
          else if (value is string sv && double.TryParse(sv, NumberStyles.Float, CultureInfo.InvariantCulture, out double ps)) d = ps;
          else { error = $"'{input.GhName}' needs a number ({input.RangeText})."; return null; }
          if (d < input.Min || d > input.Max)
            error = $"'{input.GhName}' = {d.ToString(CultureInfo.InvariantCulture)} is outside {input.RangeText}; clamped.";
          return InputSetting.StoreNumber(input.Snap(d));
        }
        case InputKind.Toggle:
          if (value is bool b) return b ? "true" : "false";
          if (value is string st && bool.TryParse(st, out bool pb)) return pb ? "true" : "false";
          if (value is double n) return n != 0 ? "true" : "false";
          error = $"'{input.GhName}' needs true or false."; return null;
        case InputKind.List:
        {
          string s = value as string ?? (value is double li && li >= 0 && li < input.Items.Count && li == Math.Floor(li) ? input.Items[(int)li] : null);
          string item = s == null ? null : input.Items.FirstOrDefault(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase));
          if (item == null) { error = $"'{input.GhName}' must be one of: {string.Join(", ", input.Items)}."; return null; }
          return item;
        }
        default:
          if (value == null) return string.Empty;
          if (value is string g && Guid.TryParse(g, out Guid id)) return id.ToString();
          error = $"'{input.GhName}' needs the id of a {(input.Kind == InputKind.Surface ? "surface" : "curve")} in the model (or null to unlink)."; return null;
      }
    }

    public static InputSetting FindInput(GorillaDefinition def, string name) =>
      def.Inputs.FirstOrDefault(i => string.Equals(i.GhName, name, StringComparison.Ordinal))
      ?? def.Inputs.FirstOrDefault(i => string.Equals(i.GhName, name, StringComparison.OrdinalIgnoreCase))
      ?? def.Inputs.FirstOrDefault(i => string.Equals(i.Label, name, StringComparison.OrdinalIgnoreCase));

    public static Dictionary<string, object> Describe(GorillaDefinition def) => new Dictionary<string, object>
    {
      ["id"] = def.Id,
      ["name"] = def.Name,
      ["source"] = def.IsPython ? (def.IsEmbeddedScript ? "python-embedded" : "python-file") : "grasshopper",
      ["file"] = def.IsEmbeddedScript ? null : def.GhPath,
      ["planeMode"] = def.PlaneMode.ToString(),
      ["inputs"] = def.Inputs.Select(i =>
      {
        var d = new Dictionary<string, object>
        {
          ["name"] = i.GhName,
          ["label"] = i.Label,
          ["kind"] = KindName(i),
          ["visible"] = i.Visible,
          ["inPresets"] = def.IsPresetInput(i.Id),
        };
        if (i.Kind == InputKind.Number) { d["min"] = i.Min; d["max"] = i.Max; d["decimals"] = i.DisplayDecimals; }
        if (i.Kind == InputKind.List) d["items"] = i.Items.ToList();
        if (!i.IsLinked) d["default"] = ToJsonValue(i, i.EffectiveDefault);
        return (object)d;
      }).ToList(),
      ["outputs"] = def.Outputs.Select(o => (object)new Dictionary<string, object>
      {
        ["name"] = o.Name, ["enabled"] = o.Enabled, ["layer"] = string.IsNullOrWhiteSpace(o.Layer) ? null : o.Layer,
      }).ToList(),
      ["presets"] = def.Presets.Select(p => (object)new Dictionary<string, object>
      {
        ["name"] = p.Name,
        ["values"] = def.PresetInputs.Select(def.Input).Where(i => i != null)
          .ToDictionary(i => i.GhName, i => ToJsonValue(i, p.Get(i.Id) ?? i.EffectiveDefault)),
      }).ToList(),
    };

    /// <summary>
    /// Applies a configure request to <paramref name="def"/> (a copy the caller saves when there are no errors):
    /// { "name", "planeMode": "Block"|"World",
    ///   "inputs":  { "&lt;name&gt;": { "label", "visible", "default", "inPresets" } },
    ///   "order":   ["&lt;name&gt;", …],
    ///   "outputs": { "&lt;name&gt;": { "enabled", "layer" } },
    ///   "presets": { "&lt;preset&gt;": { "&lt;input&gt;": value, … } | null }   (null removes a preset)
    ///   "replacePresets": true }   (drop presets not listed)
    /// Script and file changes are handled by the caller (they need the document).
    /// </summary>
    public static void ApplyConfig(GorillaDefinition def, Dictionary<string, object> req, List<string> errors, List<string> notes)
    {
      if (req.TryGetValue("name", out object name) && name is string n && n.Trim().Length > 0) def.Name = n.Trim();

      if (req.TryGetValue("planeMode", out object pm) && pm != null)
      {
        if (pm is string ps && Enum.TryParse(ps, true, out PlaneMode mode)) def.PlaneMode = mode;
        else errors.Add("planeMode must be \"Block\" or \"World\".");
      }

      if (req.TryGetValue("inputs", out object ins) && ins is Dictionary<string, object> inputs)
        foreach (var kv in inputs)
        {
          var input = FindInput(def, kv.Key);
          if (input == null) { errors.Add($"No input '{kv.Key}'. Inputs: {string.Join(", ", def.Inputs.Select(i => i.GhName))}."); continue; }
          if (!(kv.Value is Dictionary<string, object> cfg)) { errors.Add($"inputs.{kv.Key} must be an object."); continue; }
          if (cfg.TryGetValue("label", out object lb)) input.DisplayName = lb as string;
          if (cfg.TryGetValue("visible", out object vis))
          {
            if (vis is bool v) input.Visible = v; else errors.Add($"inputs.{kv.Key}.visible must be true or false.");
          }
          if (cfg.TryGetValue("default", out object dv))
          {
            if (dv == null) input.Default = null;
            else if (input.IsLinked) errors.Add($"'{kv.Key}' is a {KindName(input)} input: it has no default.");
            else
            {
              string stored = FromJsonValue(input, dv, out string err);
              if (stored == null) errors.Add(err);
              else { input.Default = stored; if (err != null) notes.Add(err); }
            }
          }
          if (cfg.TryGetValue("inPresets", out object ip))
          {
            if (!(ip is bool on)) errors.Add($"inputs.{kv.Key}.inPresets must be true or false.");
            else if (on && input.IsLinked) errors.Add($"'{kv.Key}' is a {KindName(input)} input and cannot be part of presets.");
            else
            {
              def.PresetInputs.Remove(input.Id);
              if (on) def.PresetInputs.Add(input.Id);
            }
          }
        }

      if (req.TryGetValue("order", out object ord) && ord is IList order)
      {
        var ordered = new List<InputSetting>();
        foreach (object o in order)
        {
          var input = o is string s ? FindInput(def, s) : null;
          if (input == null) { errors.Add($"order: no input '{o}'."); continue; }
          if (!ordered.Contains(input)) ordered.Add(input);
        }
        ordered.AddRange(def.Inputs.Where(i => !ordered.Contains(i)));
        def.Inputs = ordered;
      }

      if (req.TryGetValue("outputs", out object outs) && outs is Dictionary<string, object> outputs)
        foreach (var kv in outputs)
        {
          var output = def.Outputs.FirstOrDefault(o => string.Equals(o.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
          if (output == null) { errors.Add($"No output '{kv.Key}'. Outputs: {string.Join(", ", def.Outputs.Select(o => o.Name))}."); continue; }
          if (!(kv.Value is Dictionary<string, object> cfg)) { errors.Add($"outputs.{kv.Key} must be an object."); continue; }
          if (cfg.TryGetValue("enabled", out object en))
          {
            if (en is bool b) output.Enabled = b; else errors.Add($"outputs.{kv.Key}.enabled must be true or false.");
          }
          if (cfg.TryGetValue("layer", out object ly)) output.Layer = string.IsNullOrWhiteSpace(ly as string) ? null : ((string)ly).Trim();
        }

      if (req.TryGetValue("presets", out object pr) && pr is Dictionary<string, object> presets)
      {
        if (req.TryGetValue("replacePresets", out object rp) && rp is bool replace && replace)
          def.Presets.RemoveAll(p => !presets.ContainsKey(p.Name));
        foreach (var kv in presets)
        {
          var existing = def.Preset(kv.Key);
          if (kv.Value == null) { if (existing != null) def.Presets.Remove(existing); continue; }
          if (!(kv.Value is Dictionary<string, object> values)) { errors.Add($"presets.{kv.Key} must be an object of input values, or null."); continue; }
          var preset = existing ?? new PresetSetting { Name = kv.Key };
          foreach (var v in values)
          {
            var input = FindInput(def, v.Key);
            if (input == null) { errors.Add($"presets.{kv.Key}: no input '{v.Key}'."); continue; }
            if (input.IsLinked) { errors.Add($"presets.{kv.Key}: '{v.Key}' is a {KindName(input)} input and cannot be in a preset."); continue; }
            string stored = FromJsonValue(input, v.Value, out string err);
            if (stored == null) { errors.Add($"presets.{kv.Key}: {err}"); continue; }
            if (err != null) notes.Add($"presets.{kv.Key}: {err}");
            if (!def.IsPresetInput(input.Id)) { def.PresetInputs.Add(input.Id); notes.Add($"'{input.GhName}' is now set by presets."); }
            preset.Set(input.Id, stored);
          }
          if (existing == null) def.Presets.Add(preset);
        }
      }
    }

    // --- small helpers for reading requests -------------------------------------------------

    public static string Str(Dictionary<string, object> d, string key) =>
      d.TryGetValue(key, out object v) ? v as string : null;

    public static bool TryVector(object v, out double x, out double y, out double z)
    {
      x = y = z = 0;
      if (!(v is IList l) || l.Count < 2 || l.Count > 3) return false;
      var n = l.Cast<object>().Select(o => o is double d ? (double?)d : null).ToList();
      if (n.Any(d => d == null)) return false;
      x = n[0].Value; y = n[1].Value; z = n.Count > 2 ? n[2].Value : 0;
      return true;
    }
  }
}
