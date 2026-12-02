// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Rhino.Collections;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Gorilla
{
  /// <summary>
  /// What a Gorilla Block carries on its instance object (user dictionary "Gorilla.Block"):
  /// which Gorilla Settings drive it, the chosen preset and its own input values.
  /// Also a copy of the settings, so the block still works when pasted into another file.
  /// </summary>
  internal sealed class GorillaBlockData
  {
    public const string DictKey = "Gorilla.Block";

    public Guid DefinitionId { get; set; }
    /// <summary>Selected preset name, or null for custom values.</summary>
    public string Preset { get; set; }
    public Dictionary<Guid, string> Values { get; } = new Dictionary<Guid, string>();
    /// <summary>The transform the geometry was generated for (World plane mode).</summary>
    public Transform? GeneratedFor { get; set; }
    public string DefinitionSnapshot { get; set; }
    /// <summary>Last known shape (world coordinates) of each linked curve or surface, used when it is deleted or the block is pasted elsewhere.</summary>
    public Dictionary<Guid, GeometryBase> LinkedShapes { get; } = new Dictionary<Guid, GeometryBase>();

    public static bool IsGorilla(RhinoObject obj) =>
      obj is InstanceObject && obj.Attributes?.UserDictionary != null &&
      obj.Attributes.UserDictionary.ContainsKey(DictKey);

    public static GorillaBlockData Read(RhinoObject obj)
    {
      if (!IsGorilla(obj)) return null;
      if (!obj.Attributes.UserDictionary.TryGetDictionary(DictKey, out ArchivableDictionary d)) return null;

      var data = new GorillaBlockData();
      if (d.TryGetString("DefinitionId", out string id) && Guid.TryParse(id, out Guid g)) data.DefinitionId = g;
      if (d.TryGetString("Preset", out string preset) && !string.IsNullOrEmpty(preset)) data.Preset = preset;
      if (d.TryGetString("Definition", out string snap)) data.DefinitionSnapshot = snap;
      if (d.TryGetString("GeneratedFor", out string xf)) data.GeneratedFor = ParseXform(xf);
      if (d.TryGetDictionary("Values", out ArchivableDictionary values))
        foreach (string key in values.Keys)
          if (Guid.TryParse(key, out Guid k) && values.TryGetString(key, out string v)) data.Values[k] = v;
      if (d.TryGetDictionary("Curves", out ArchivableDictionary curves))
        foreach (string key in curves.Keys)
          if (Guid.TryParse(key, out Guid k) && curves.TryGetValue(key, out object o) && o is GeometryBase shape) data.LinkedShapes[k] = shape;
      return data;
    }

    public GorillaBlockData Clone()
    {
      var c = new GorillaBlockData
      {
        DefinitionId = DefinitionId,
        Preset = Preset,
        GeneratedFor = GeneratedFor,
        DefinitionSnapshot = DefinitionSnapshot,
      };
      foreach (var kv in Values) c.Values[kv.Key] = kv.Value;
      foreach (var kv in LinkedShapes) c.LinkedShapes[kv.Key] = kv.Value;
      return c;
    }

    public void WriteTo(ObjectAttributes attributes)
    {
      var d = new ArchivableDictionary();
      d.Set("Version", 2);
      d.Set("DefinitionId", DefinitionId.ToString());
      d.Set("Preset", Preset ?? string.Empty);
      d.Set("Definition", DefinitionSnapshot ?? string.Empty);
      if (GeneratedFor.HasValue) d.Set("GeneratedFor", FormatXform(GeneratedFor.Value));
      var values = new ArchivableDictionary();
      foreach (var kv in Values) values.Set(kv.Key.ToString(), kv.Value ?? string.Empty);
      d.Set("Values", values);
      var curves = new ArchivableDictionary();
      foreach (var kv in LinkedShapes) if (kv.Value != null) curves.Set(kv.Key.ToString(), kv.Value);
      d.Set("Curves", curves);
      attributes.UserDictionary.Set(DictKey, d);
    }

    /// <summary>
    /// The value every input gets for this block: hidden inputs use the settings default,
    /// preset inputs use the selected preset, the rest use the block's own values.
    /// </summary>
    public Dictionary<Guid, string> Resolve(GorillaDefinition def)
    {
      var preset = def.Preset(Preset);
      var result = new Dictionary<Guid, string>();
      foreach (var input in def.Inputs)
      {
        string v = null;
        if (input.Visible)
        {
          if (preset != null && def.IsPresetInput(input.Id)) v = preset.Get(input.Id);
          if (v == null) Values.TryGetValue(input.Id, out v);
        }
        result[input.Id] = input.Normalize(v ?? input.Default ?? input.GhDefault);
      }
      return result;
    }

    /// <summary>
    /// Sets one input as the user edited it. Editing an input that the active preset
    /// drives switches the block to custom values (keeping the preset's other values).
    /// </summary>
    public void SetValue(GorillaDefinition def, Guid input, string value)
    {
      if (Preset != null && def.IsPresetInput(input))
      {
        var resolved = Resolve(def);
        foreach (Guid id in def.PresetInputs) Values[id] = resolved[id];
        Preset = null;
      }
      Values[input] = value;
    }

    public void SetPreset(GorillaDefinition def, string presetName)
    {
      string next = def.Preset(presetName)?.Name;
      if (next == null && Preset != null)
      {
        // Going to Custom: start from the values the preset gave, so nothing jumps.
        var resolved = Resolve(def);
        foreach (Guid id in def.PresetInputs) Values[id] = resolved[id];
      }
      Preset = next;
    }

    private static string FormatXform(Transform x)
    {
      var parts = new List<string>();
      for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++)
          parts.Add(x[r, c].ToString("R", CultureInfo.InvariantCulture));
      return string.Join(" ", parts);
    }

    private static Transform? ParseXform(string s)
    {
      var p = (s ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
      if (p.Length != 16) return null;
      var x = new Transform();
      for (int i = 0; i < 16; i++)
      {
        if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return null;
        x[i / 4, i % 4] = v;
      }
      return x;
    }

    public static bool SameXform(Transform a, Transform b, double tol = 1e-9)
    {
      for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++)
          if (Math.Abs(a[r, c] - b[r, c]) > tol * Math.Max(1.0, Math.Abs(a[r, c]))) return false;
      return true;
    }
  }
}
