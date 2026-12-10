// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Rhino;

namespace Gorilla
{
  internal enum PlaneMode
  {
    /// <summary>Generate at World XY, then place the result with the block's transform.</summary>
    Block,
    /// <summary>Generate in place, at the block's real position (re-runs when the block moves).</summary>
    World,
  }

  [DataContract]
  internal sealed class OutputSetting
  {
    [DataMember(Order = 0)] public Guid Id { get; set; }        // InstanceGuid of the Gorilla Output component
    [DataMember(Order = 1)] public string Name { get; set; }    // its nickname
    [DataMember(Order = 2)] public bool Enabled { get; set; } = true;
    [DataMember(Order = 3)] public string Layer { get; set; }   // empty = layer from Grasshopper / current
  }

  [DataContract]
  internal sealed class PresetValue
  {
    [DataMember(Order = 0)] public Guid Input { get; set; }
    [DataMember(Order = 1)] public string Value { get; set; }
  }

  [DataContract]
  internal sealed class PresetSetting
  {
    [DataMember(Order = 0)] public string Name { get; set; }
    [DataMember(Order = 1)] public List<PresetValue> Values { get; set; } = new List<PresetValue>();

    public string Get(Guid input) => Values?.FirstOrDefault(v => v.Input == input)?.Value;

    public void Set(Guid input, string value)
    {
      Values = Values ?? new List<PresetValue>();
      Values.RemoveAll(v => v.Input == input);
      if (value != null) Values.Add(new PresetValue { Input = input, Value = value });
    }
  }

  /// <summary>
  /// "Gorilla Settings": the layer between a Gorilla Block and its Grasshopper file.
  /// One definition can drive many blocks. It says which .gh file to run, how the plane
  /// is handled, how each input appears (name, visible, default), what each output does
  /// (on/off, layer) and which presets exist (e.g. standard door sizes).
  ///
  /// Stored as JSON in the .3dm (document strings), exportable as a .gorilla file.
  /// </summary>
  [DataContract]
  internal sealed class GorillaDefinition
  {
    [DataMember(Order = 0)] public int FormatVersion { get; set; } = 1;
    [DataMember(Order = 1)] public Guid Id { get; set; } = Guid.NewGuid();
    [DataMember(Order = 2)] public string Name { get; set; }
    [DataMember(Order = 3)] public string GhPath { get; set; }
    [DataMember(Order = 4)] public string GhRelativePath { get; set; }
    [DataMember(Order = 5)] public string PlaneModeName { get; set; } = nameof(PlaneMode.Block);
    [DataMember(Order = 6)] public List<InputSetting> Inputs { get; set; } = new List<InputSetting>();
    [DataMember(Order = 7)] public List<OutputSetting> Outputs { get; set; } = new List<OutputSetting>();
    [DataMember(Order = 8)] public List<Guid> PresetInputs { get; set; } = new List<Guid>();
    [DataMember(Order = 9)] public List<PresetSetting> Presets { get; set; } = new List<PresetSetting>();
    /// <summary>"Grasshopper" or "Python". GhPath is the source file of either kind.</summary>
    [DataMember(Order = 10)] public string SourceKindName { get; set; } = "Grasshopper";
    /// <summary>The Python script when it is embedded in the .3dm (no GhPath).</summary>
    [DataMember(Order = 11)] public string ScriptCode { get; set; }

    public bool IsPython => string.Equals(SourceKindName, "Python", StringComparison.OrdinalIgnoreCase);
    public bool IsEmbeddedScript => IsPython && string.IsNullOrEmpty(GhPath);

    public static bool IsPythonFile(string path) =>
      string.Equals(Path.GetExtension(path ?? ""), ".py", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Grasshopper: door.gh", "Python: door.py" or "Python (embedded)".</summary>
    public string SourceLabel =>
      !IsPython ? $"Grasshopper: {Path.GetFileName(GhPath ?? "")}"
      : IsEmbeddedScript ? "Python (embedded in the .3dm)" : $"Python: {Path.GetFileName(GhPath)}";

    /// <summary>The Python script: the embedded code or the linked .py file.</summary>
    public string GetScriptText(RhinoDoc doc, out string error)
    {
      error = null;
      if (IsEmbeddedScript) return ScriptCode ?? string.Empty;
      string path = ResolveGhPath(doc);
      if (path == null) { error = $"Python file not found: {GhPath}"; return null; }
      try { return File.ReadAllText(path); }
      catch (Exception ex) { error = ex.Message; return null; }
    }

    public PlaneMode PlaneMode
    {
      get => Enum.TryParse(PlaneModeName, out PlaneMode m) ? m : PlaneMode.Block;
      set => PlaneModeName = value.ToString();
    }

    public InputSetting Input(Guid id) => Inputs.FirstOrDefault(i => i.Id == id);
    public PresetSetting Preset(string name) =>
      string.IsNullOrEmpty(name) ? null : Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    public bool IsPresetInput(Guid id) => PresetInputs.Contains(id);

    /// <summary>True when blocks depend on curves or surfaces in the model (and so on their own position).</summary>
    public bool HasLinkedInputs => Inputs.Any(i => i.Visible && i.IsLinked);

    /// <summary>Never null lists, even after deserialising older/edited files.</summary>
    public GorillaDefinition Repair()
    {
      Inputs = Inputs ?? new List<InputSetting>();
      Outputs = Outputs ?? new List<OutputSetting>();
      PresetInputs = PresetInputs ?? new List<Guid>();
      Presets = Presets ?? new List<PresetSetting>();
      foreach (var i in Inputs) i.Items = i.Items ?? new List<string>();
      foreach (var p in Presets) p.Values = p.Values ?? new List<PresetValue>();
      if (Id == Guid.Empty) Id = Guid.NewGuid();
      if (string.IsNullOrWhiteSpace(Name)) Name = "Gorilla Block";
      if (string.IsNullOrWhiteSpace(SourceKindName)) SourceKindName = IsPythonFile(GhPath) ? "Python" : "Grasshopper";
      return this;
    }

    /// <summary>Normalises defaults and preset values against the current ranges/items.</summary>
    public void Normalize()
    {
      Repair();
      PresetInputs = PresetInputs.Where(id => Input(id) != null && !Input(id).IsLinked).Distinct().ToList();
      foreach (var i in Inputs)
        if (i.Default != null) i.Default = i.Normalize(i.Default);
      foreach (var p in Presets)
      {
        p.Values = p.Values.Where(v => PresetInputs.Contains(v.Input)).ToList();
        foreach (var v in p.Values) v.Value = Input(v.Input).Normalize(v.Value);
      }
    }

    // --- Grasshopper sync ------------------------------------------------------------

    /// <summary>
    /// Merges what is currently in the .gh file: new inputs/outputs are added with
    /// default configuration, removed ones are dropped, existing configuration is kept.
    /// Inputs are matched by component id, then by nickname (so a re-created slider
    /// with the same name keeps its settings). Returns true when anything changed.
    /// </summary>
    public bool Sync(IList<InputSetting> scannedInputs, IList<OutputSetting> scannedOutputs)
    {
      Repair();
      string before = ToJson(false);

      var unmatched = Inputs.ToList();
      var mapped = new Dictionary<InputSetting, InputSetting>(); // scanned -> existing
      foreach (var s in scannedInputs)
      {
        var hit = unmatched.FirstOrDefault(o => o.Id == s.Id)
               ?? unmatched.FirstOrDefault(o => o.KindName == s.KindName &&
                                                string.Equals(o.GhName, s.GhName, StringComparison.Ordinal));
        if (hit != null) { mapped[s] = hit; unmatched.Remove(hit); }
      }

      var result = new List<InputSetting>();
      // existing order first
      foreach (var old in Inputs)
      {
        var s = mapped.FirstOrDefault(kv => kv.Value == old).Key;
        if (s == null) continue;
        if (old.Id != s.Id)
        {
          for (int k = 0; k < PresetInputs.Count; k++) if (PresetInputs[k] == old.Id) PresetInputs[k] = s.Id;
          foreach (var p in Presets) foreach (var v in p.Values) if (v.Input == old.Id) v.Input = s.Id;
        }
        old.Id = s.Id;
        old.GhName = s.GhName;
        old.KindName = s.KindName;
        old.NumberTypeName = s.NumberTypeName;
        old.Min = s.Min; old.Max = s.Max; old.Decimals = s.Decimals;
        old.Items = s.Items.ToList();
        old.GhDefault = s.GhDefault;
        result.Add(old);
      }
      // then new inputs in canvas order
      foreach (var s in scannedInputs)
      {
        if (mapped.ContainsKey(s)) continue;
        s.Visible = !(s.GhName ?? "").StartsWith(GorillaIds.HiddenPrefix, StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(s.DisplayName) || s.DisplayName == s.GhName)
          s.DisplayName = (s.GhName ?? "").TrimStart('_');
        result.Add(s);
      }
      Inputs = result;

      var outs = new List<OutputSetting>();
      var unmatchedOut = Outputs.ToList();
      foreach (var s in scannedOutputs)
      {
        var hit = unmatchedOut.FirstOrDefault(o => o.Id == s.Id)
               ?? unmatchedOut.FirstOrDefault(o => string.Equals(o.Name, s.Name, StringComparison.Ordinal));
        if (hit != null)
        {
          unmatchedOut.Remove(hit);
          hit.Id = s.Id; hit.Name = s.Name;
          outs.Add(hit);
        }
        else outs.Add(s);
      }
      Outputs = outs;

      Normalize();
      return ToJson(false) != before;
    }

    // --- file location ---------------------------------------------------------------

    public void SetGhPath(string path, RhinoDoc doc)
    {
      GhPath = Path.GetFullPath(path);
      GhRelativePath = null;
      string docDir = DocumentFolder(doc);
      if (docDir == null) return;
      try
      {
        var docUri = new Uri(docDir.EndsWith(Path.DirectorySeparatorChar.ToString()) ? docDir : docDir + Path.DirectorySeparatorChar);
        GhRelativePath = Uri.UnescapeDataString(docUri.MakeRelativeUri(new Uri(GhPath)).ToString())
          .Replace('/', Path.DirectorySeparatorChar);
      }
      catch { /* different drive: absolute path only */ }
    }

    /// <summary>Absolute path, then relative to the .3dm, then same file name next to the .3dm.</summary>
    public string ResolveGhPath(RhinoDoc doc)
    {
      if (!string.IsNullOrEmpty(GhPath) && File.Exists(GhPath)) return GhPath;
      string docDir = DocumentFolder(doc);
      if (docDir == null) return null;
      if (!string.IsNullOrEmpty(GhRelativePath))
      {
        string c = Path.GetFullPath(Path.Combine(docDir, GhRelativePath));
        if (File.Exists(c)) return c;
      }
      if (!string.IsNullOrEmpty(GhPath))
      {
        string c = Path.Combine(docDir, Path.GetFileName(GhPath));
        if (File.Exists(c)) return c;
      }
      return null;
    }

    private static string DocumentFolder(RhinoDoc doc)
    {
      string p = doc?.Path;
      return string.IsNullOrEmpty(p) ? null : Path.GetDirectoryName(p);
    }

    // --- JSON --------------------------------------------------------------------------

    public string ToJson(bool indent = true)
    {
      var ser = new DataContractJsonSerializer(typeof(GorillaDefinition));
      using (var ms = new MemoryStream())
      {
        using (var w = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, indent, "  "))
        {
          ser.WriteObject(w, this);
          w.Flush();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
      }
    }

    public static GorillaDefinition FromJson(string json)
    {
      if (string.IsNullOrWhiteSpace(json)) return null;
      try
      {
        var ser = new DataContractJsonSerializer(typeof(GorillaDefinition));
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
          return (ser.ReadObject(ms) as GorillaDefinition)?.Repair();
      }
      catch { return null; }
    }

    public GorillaDefinition Clone() => FromJson(ToJson(false));
  }
}
