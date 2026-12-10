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
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Rhino;

namespace Gorilla
{
  /// <summary>
  /// Runs Python 3 scripts through Rhino 8's own script runtime (Rhino.Runtime.Code, the
  /// engine behind Rhino's Script Editor). That assembly ships with Rhino but not with the
  /// RhinoCommon SDK, so it is used by reflection.
  ///
  /// Gorilla adds one line in front of the script that defines
  /// <c>add(geometry, layer=None, name=None, color=None, output='Output')</c>; everything
  /// passed to add() comes back as rows [output, geometry, layer, name, color].
  /// </summary>
  internal static class PythonEngine
  {
    private const string ItemsVariable = "__gorilla_items";

    // One line, so line numbers in error messages are off by exactly one (corrected below).
    private const string Prelude =
      "__gorilla_items = []; exec(\"def add(geometry, layer=None, name=None, color=None, output='Output'):\\n" +
      "    items = geometry if isinstance(geometry, (list, tuple)) else [geometry]\\n" +
      "    for g in items:\\n" +
      "        __gorilla_items.append([str(output), g, layer or '', name or '', list(color) if color else []])\\n\")\n";

    private static object _language;           // Rhino.Runtime.Code.Languages.ILanguage (Python 3)
    private static Assembly _asm;
    private static string _cachedSource;
    private static object _cachedCode;         // Rhino.Runtime.Code.Code

    public sealed class Row
    {
      public string Output;
      public object Geometry;
      public string Layer;
      public string Name;
      public int[] Color;
    }

    /// <summary>Runs <paramref name="script"/> with the given variables; returns the add() rows.</summary>
    public static List<Row> Run(string script, IDictionary<string, object> variables, out string error)
    {
      error = null;
      try
      {
        if (!EnsureLanguage(out error)) return null;

        string source = Prelude + StripShebang(script ?? string.Empty);
        if (!ReferenceEquals(_cachedSource, source) && _cachedSource != source)
        {
          Type iLanguage = _asm.GetType("Rhino.Runtime.Code.Languages.ILanguage", true);
          _cachedCode = iLanguage.GetMethod("CreateCode", new[] { typeof(string) }).Invoke(_language, new object[] { source });
          _cachedSource = source;
        }

        Type ctxType = _asm.GetType("Rhino.Runtime.Code.Execution.RunContext", true);
        object ctx = Activator.CreateInstance(ctxType, "gorilla", false, false);
        ctxType.GetProperty("AutoApplyParams")?.SetValue(ctx, true);

        object inputs = ctxType.GetProperty("Inputs").GetValue(ctx);
        MethodInfo set = inputs.GetType().GetMethods()
          .First(m => m.Name == "Set" && !m.IsGenericMethod && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(string));
        object[] defaults = set.GetParameters().Skip(2).Select(p => p.HasDefaultValue ? p.DefaultValue : (object)false).ToArray();
        foreach (var kv in variables)
          set.Invoke(inputs, new[] { kv.Key, kv.Value, defaults[0], defaults[1] });

        // Declare the output with a value (null), like Set(name, null): the one-argument Set(name)
        // makes Run fail with "The given key was not present in the dictionary" (Rhino 8.38).
        object outputs = ctxType.GetProperty("Outputs").GetValue(ctx);
        MethodInfo setOut = outputs.GetType().GetMethods()
          .First(m => m.Name == "Set" && !m.IsGenericMethod && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(string));
        object[] outDefaults = setOut.GetParameters().Skip(2).Select(p => p.HasDefaultValue ? p.DefaultValue : (object)false).ToArray();
        setOut.Invoke(outputs, new[] { ItemsVariable, null, outDefaults[0], outDefaults[1] });

        _cachedCode.GetType().GetMethod("Run", new[] { ctxType }).Invoke(_cachedCode, new[] { ctx });

        var tryGet = outputs.GetType().GetMethods()
          .First(m => m.Name == "TryGet" && !m.IsGenericMethod && m.GetParameters()[0].ParameterType == typeof(string));
        var args = new object[] { ItemsVariable, null };
        tryGet.Invoke(outputs, args);
        return ToRows(args[1]);
      }
      catch (TargetInvocationException ex)
      {
        error = Clean(ex.InnerException ?? ex);
        return null;
      }
      catch (Exception ex)
      {
        error = Clean(ex);
        return null;
      }
    }

    // Rhino's script plug-in (RhinoCodePlugin): it registers the script languages, Python 3 among
    // them. In a fresh Rhino it only starts when the Script Editor is opened, so Gorilla starts it.
    private static readonly Guid RhinoCodePlugInId = new Guid("c9cba87a-23ce-4f15-a918-97645c05cde7");

    private static bool EnsureLanguage(out string error)
    {
      error = null;
      if (_language != null) return true;

      try { Rhino.PlugIns.PlugIn.LoadPlugIn(RhinoCodePlugInId); }
      catch { /* not fatal: the runtime may already be up */ }

      _asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rhino.Runtime.Code");
      if (_asm == null)
      {
        try { _asm = Assembly.Load("Rhino.Runtime.Code"); }
        catch { error = "Python needs Rhino 8's script runtime (Rhino.Runtime.Code), which was not found."; return false; }
      }

      Type rhinoCode = _asm.GetType("Rhino.Runtime.Code.RhinoCode", true);
      Type specType = _asm.GetType("Rhino.Runtime.Code.Languages.LanguageSpec", true);
      Type iLanguage = _asm.GetType("Rhino.Runtime.Code.Languages.ILanguage", true);
      object registry = rhinoCode.GetProperty("Languages").GetValue(null);
      object python3 = specType.GetProperty("Python3").GetValue(null);
      Type regType = registry.GetType();
      Func<object> latest = () => regType.GetMethod("QueryLatest", new[] { specType })?.Invoke(registry, new[] { python3 });

      object language = latest();
      if (language == null)
      {
        // Load it the way the Script Editor does (first use can install Python, with a progress bar).
        RhinoApp.WriteLine("Gorilla: starting Python 3 (the first time can take a few seconds)…");
        try
        {
          object reporter = CreateLoadReporter();
          MethodInfo wait = regType.GetMethods().FirstOrDefault(m => m.Name == "WaitLoadComplete" &&
            m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == specType);
          if (reporter != null && wait != null) wait.Invoke(registry, new[] { python3, reporter });
        }
        catch (Exception ex) { RhinoApp.WriteLine("Gorilla: loading Python 3: " + (ex.InnerException ?? ex).Message); }
        language = latest();
      }
      if (language == null && regType.GetMethod("Query", Type.EmptyTypes)?.Invoke(registry, null) is IEnumerable loaded)
      {
        // Already loaded, but not matched by the spec (other Rhino service release).
        language = loaded.Cast<object>().FirstOrDefault(l => (iLanguage.GetProperty("Id")?.GetValue(l)?.ToString() ?? "")
          .IndexOf("pythonnet", StringComparison.OrdinalIgnoreCase) >= 0);
      }
      if (language == null && regType.GetMethod("QueryAwaiting", new[] { specType })?.Invoke(registry, new[] { python3 }) is IEnumerable waiting)
      {
        // Last resort: the registry's own loader for Python 3.
        foreach (object w in waiting)
        {
          if (w.GetType().GetProperty("Loader")?.GetValue(w) is Delegate loader) language = loader.DynamicInvoke();
          if (language != null) break;
        }
      }
      if (language == null)
      {
        error = "Python 3 could not be started in this Rhino. Opening the Script Editor once (Tools > Script > Edit) installs it.";
        return false;
      }

      regType.GetMethod("WaitStatusComplete", new[] { iLanguage })?.Invoke(registry, new[] { language });
      _language = language;
      return true;
    }

    /// <summary>Rhino's own load reporter (shows progress in Rhino's status bar), if available.</summary>
    private static object CreateLoadReporter()
    {
      const string name = "RhinoCodePlatform.Rhino3D.Languages.RhinoProgressBarLanguageLoadReporter";
      Type t = AppDomain.CurrentDomain.GetAssemblies()
        .Where(a => a.GetName().Name == "RhinoCodePlatform.Rhino3D")
        .Select(a => a.GetType(name, false)).FirstOrDefault(x => x != null);
      if (t == null)
      {
        try { t = Assembly.Load("RhinoCodePlatform.Rhino3D").GetType(name, false); }
        catch { return null; }
      }
      return t == null ? null : Activator.CreateInstance(t);
    }

    private static List<Row> ToRows(object value)
    {
      var rows = new List<Row>();
      if (!(value is IEnumerable list)) return rows;
      foreach (object item in list)
      {
        var r = (item as IEnumerable)?.Cast<object>().ToList();
        if (r == null || r.Count < 5) continue;
        int[] color = (r[4] as IEnumerable)?.Cast<object>().Select(c => Convert.ToInt32(c)).ToArray() ?? new int[0];
        rows.Add(new Row
        {
          Output = r[0] as string ?? "Output",
          Geometry = r[1],
          Layer = r[2] as string ?? "",
          Name = r[3] as string ?? "",
          Color = color.Length >= 3 ? color : null,
        });
      }
      return rows;
    }

    /// <summary>The script's own first line may be "#! python3"; it is replaced by the prelude.</summary>
    private static string StripShebang(string script) =>
      script.StartsWith("#!") ? "#" + script.Substring(2) : script;

    private static string Clean(Exception ex)
    {
      string msg = (ex.Message ?? ex.GetType().Name).Replace("\r", "");
      msg = string.Join(" / ", msg.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Traceback")).Take(4));
      // The prelude adds one line in front of the script.
      msg = Regex.Replace(msg, @"line (\d+)", m => "line " + Math.Max(1, int.Parse(m.Groups[1].Value) - 1));

      // Rhino's ExecuteException carries the position as "[line:column]".
      if (!msg.Contains("line "))
      {
        string pos = ex.GetType().GetProperty("Position")?.GetValue(ex)?.ToString();
        Match p = pos == null ? Match.Empty : Regex.Match(pos, @"(\d+)\s*:\s*\d+");
        if (p.Success) msg += $" (line {Math.Max(1, int.Parse(p.Groups[1].Value) - 1)})";
      }
      return msg;
    }
  }
}
