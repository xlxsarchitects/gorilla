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
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Gorilla
{
  /// <summary>
  /// Reads the inputs and outputs a Python script declares in comment lines, the Python
  /// counterpart of the sliders, value lists and Gorilla components in a Grasshopper file:
  /// <code>
  /// # @number  width   min=400 max=1200 default=900 decimals=0 label="Width"
  /// # @integer steps   min=3 max=30 default=12
  /// # @even / @odd     like @integer
  /// # @list    style   items="Single|Double|Sliding" default=Single
  /// # @toggle  glass   default=true
  /// # @curve   outline        (a curve/polyline picked in Rhino; also outline_plane)
  /// # @surface facade         (a surface/polysurface picked in Rhino; also facade_plane)
  /// # @output  frame
  /// </code>
  /// Each name becomes a Python variable. Names starting with "_" start out hidden.
  /// </summary>
  internal static class PythonHeader
  {
    private static readonly Regex Line = new Regex(@"^\s*#\s*@(?<kind>[A-Za-z]+)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?<rest>.*)$");
    private static readonly Regex Pair = new Regex(@"(?<key>[A-Za-z]+)\s*=\s*(?:""(?<q>[^""]*)""|'(?<s>[^']*)'|(?<v>\S+))");
    private static readonly HashSet<string> Reserved = new HashSet<string> { "plane", "add" };

    public sealed class Result
    {
      public List<InputSetting> Inputs { get; } = new List<InputSetting>();
      public List<OutputSetting> Outputs { get; } = new List<OutputSetting>();
      public List<string> Warnings { get; } = new List<string>();
    }

    public static Result Parse(string code)
    {
      var result = new Result();
      var names = new HashSet<string>(StringComparer.Ordinal);
      string[] lines = (code ?? string.Empty).Replace("\r\n", "\n").Split('\n');

      for (int i = 0; i < lines.Length; i++)
      {
        Match m = Line.Match(lines[i]);
        if (!m.Success) continue;
        string kind = m.Groups["kind"].Value.ToLowerInvariant();
        string name = m.Groups["name"].Value;
        var args = Pair.Matches(m.Groups["rest"].Value).Cast<Match>()
          .ToDictionary(p => p.Groups["key"].Value.ToLowerInvariant(),
                        p => p.Groups["q"].Success ? p.Groups["q"].Value : p.Groups["s"].Success ? p.Groups["s"].Value : p.Groups["v"].Value);
        string where = $"line {i + 1}";

        if (kind == "output")
        {
          if (result.Outputs.Any(o => o.Name == name)) { result.Warnings.Add($"{where}: output '{name}' is declared twice."); continue; }
          result.Outputs.Add(new OutputSetting { Id = IdFor("output", name), Name = name, Enabled = true });
          continue;
        }

        if (Reserved.Contains(name)) { result.Warnings.Add($"{where}: '{name}' is a reserved name, choose another."); continue; }
        if (!names.Add(name)) { result.Warnings.Add($"{where}: input '{name}' is declared twice."); continue; }

        var s = new InputSetting { Id = IdFor("input", name), GhName = name };
        args.TryGetValue("label", out string label);
        s.DisplayName = string.IsNullOrWhiteSpace(label) ? name : label;

        switch (kind)
        {
          case "number":
          case "float":
          case "integer":
          case "int":
          case "even":
          case "odd":
            s.Kind = InputKind.Number;
            s.NumberType = kind == "even" ? NumberType.Even : kind == "odd" ? NumberType.Odd
                         : kind == "integer" || kind == "int" ? NumberType.Integer : NumberType.Float;
            double min = Num(args, "min", 0), max = Num(args, "max", s.NumberType == NumberType.Float ? 1 : 10);
            if (max < min) { double t = min; min = max; max = t; result.Warnings.Add($"{where}: min and max of '{name}' were swapped."); }
            s.Min = min; s.Max = max;
            s.Decimals = s.NumberType == NumberType.Float ? (int)Num(args, "decimals", 2) : 0;
            s.GhDefault = InputSetting.StoreNumber(s.Snap(Num(args, "default", min)));
            break;

          case "list":
          case "choice":
            s.Kind = InputKind.List;
            args.TryGetValue("items", out string items);
            s.Items = (items ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
              .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (s.Items.Count == 0) { result.Warnings.Add($"{where}: list '{name}' has no items (items=\"A|B|C\")."); s.Items.Add("(none)"); }
            args.TryGetValue("default", out string def);
            s.GhDefault = s.Items.Contains(def) ? def : s.Items[0];
            break;

          case "toggle":
          case "bool":
          case "boolean":
            s.Kind = InputKind.Toggle;
            args.TryGetValue("default", out string b);
            s.GhDefault = string.Equals(b, "true", StringComparison.OrdinalIgnoreCase) || b == "1" ? "true" : "false";
            break;

          case "curve":
            s.Kind = InputKind.Curve;
            s.GhDefault = string.Empty;
            break;

          case "surface":
          case "srf":
            s.Kind = InputKind.Surface;
            s.GhDefault = string.Empty;
            break;

          default:
            result.Warnings.Add($"{where}: unknown kind '@{kind}' (use number, integer, even, odd, list, toggle, curve, surface or output).");
            names.Remove(name);
            continue;
        }
        result.Inputs.Add(s);
      }

      if (result.Outputs.Count == 0)
        result.Outputs.Add(new OutputSetting { Id = IdFor("output", "Output"), Name = "Output", Enabled = true });
      return result;
    }

    /// <summary>Stable id for a declared name, so settings survive edits of the script.</summary>
    public static Guid IdFor(string kind, string name)
    {
      using (var md5 = MD5.Create())
        return new Guid(md5.ComputeHash(Encoding.UTF8.GetBytes("gorilla.python." + kind + ":" + name)));
    }

    private static double Num(Dictionary<string, string> args, string key, double fallback) =>
      args.TryGetValue(key, out string v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : fallback;

    /// <summary>A starting script for a new Python Gorilla Block.</summary>
    public const string Template =
@"#! python3
# Gorilla Block script
#
# Inputs, shown on the Gorilla Block page in Rhino's Properties panel:
# @number width   min=400 max=1200 default=900 decimals=0 label=""Width""
# @number height  min=1000 max=2600 default=2100 decimals=0 label=""Height""
# @number depth   min=20 max=200 default=60 decimals=0 label=""Depth""
# @toggle outline default=true label=""Outline""
#
# Outputs (each can be switched off or put on a layer in Gorilla Settings):
# @output panel
# @output lines
#
# Also available: plane (the block's plane) and
#   add(geometry, layer=None, name=None, color=None, output='Output')
import Rhino.Geometry as rg

box = rg.Box(plane, rg.Interval(0, width), rg.Interval(0, depth), rg.Interval(0, height))
add(box.ToBrep(), layer=""Gorilla::Panel"", output=""panel"")

if outline:
    front = rg.Plane(plane.Origin, plane.XAxis, plane.ZAxis)
    rect = rg.Rectangle3d(front, width, height)
    add(rect.ToPolyline().ToPolylineCurve(), layer=""Gorilla::Lines"", color=(220, 40, 40), output=""lines"")
";
  }
}
