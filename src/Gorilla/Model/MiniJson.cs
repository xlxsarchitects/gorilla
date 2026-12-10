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
using System.Text;

namespace Gorilla
{
  /// <summary>
  /// Small, dependency-free JSON reader/writer for the Gorilla API (works on .NET Framework and .NET 7+).
  /// Objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;, numbers double.
  /// Lenient: strings and keys may also use single quotes ('…'), because Rhino's command line
  /// strips double quotes from typed text.
  /// </summary>
  internal static class MiniJson
  {
    public static object Parse(string json)
    {
      if (json == null) throw new FormatException("No JSON given.");
      int i = 0;
      object value = ReadValue(json, ref i);
      SkipWhite(json, ref i);
      if (i < json.Length) throw new FormatException($"Unexpected '{json[i]}' after the JSON value (position {i}).");
      return value;
    }

    public static Dictionary<string, object> ParseObject(string json)
    {
      if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
      return Parse(json) as Dictionary<string, object> ?? throw new FormatException("Expected a JSON object { … }.");
    }

    private static object ReadValue(string s, ref int i)
    {
      SkipWhite(s, ref i);
      if (i >= s.Length) throw new FormatException("Unexpected end of JSON.");
      char c = s[i];
      switch (c)
      {
        case '{':
        {
          var obj = new Dictionary<string, object>(StringComparer.Ordinal);
          i++;
          SkipWhite(s, ref i);
          if (i < s.Length && s[i] == '}') { i++; return obj; }
          while (true)
          {
            SkipWhite(s, ref i);
            if (i >= s.Length || (s[i] != '"' && s[i] != '\'')) throw new FormatException($"Expected a quoted key at position {i}.");
            string key = ReadString(s, ref i);
            SkipWhite(s, ref i);
            if (i >= s.Length || s[i] != ':') throw new FormatException($"Expected ':' at position {i}.");
            i++;
            obj[key] = ReadValue(s, ref i);
            SkipWhite(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            if (i < s.Length && s[i] == '}') { i++; return obj; }
            throw new FormatException($"Expected ',' or '}}' at position {i}.");
          }
        }
        case '[':
        {
          var list = new List<object>();
          i++;
          SkipWhite(s, ref i);
          if (i < s.Length && s[i] == ']') { i++; return list; }
          while (true)
          {
            list.Add(ReadValue(s, ref i));
            SkipWhite(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            if (i < s.Length && s[i] == ']') { i++; return list; }
            throw new FormatException($"Expected ',' or ']' at position {i}.");
          }
        }
        case '"':
        case '\'':
          return ReadString(s, ref i);
        case 't':
          Expect(s, ref i, "true"); return true;
        case 'f':
          Expect(s, ref i, "false"); return false;
        case 'n':
          Expect(s, ref i, "null"); return null;
        default:
        {
          int start = i;
          while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
          string num = s.Substring(start, i - start);
          if (num.Length == 0 || !double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            throw new FormatException($"Unexpected '{c}' at position {start}.");
          return d;
        }
      }
    }

    private static string ReadString(string s, ref int i)
    {
      var sb = new StringBuilder();
      char quote = s[i++]; // opening quote: " or '
      while (i < s.Length)
      {
        char c = s[i++];
        if (c == quote) return sb.ToString();
        if (c != '\\') { sb.Append(c); continue; }
        if (i >= s.Length) break;
        char e = s[i++];
        switch (e)
        {
          case 'n': sb.Append('\n'); break;
          case 'r': sb.Append('\r'); break;
          case 't': sb.Append('\t'); break;
          case 'b': sb.Append('\b'); break;
          case 'f': sb.Append('\f'); break;
          case 'u':
            if (i + 4 > s.Length) throw new FormatException("Bad \\u escape.");
            sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
            i += 4;
            break;
          default: sb.Append(e); break; // " \ /
        }
      }
      throw new FormatException("Unterminated string.");
    }

    private static void Expect(string s, ref int i, string word)
    {
      if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException($"Unexpected '{s[i]}' at position {i}.");
      i += word.Length;
    }

    private static void SkipWhite(string s, ref int i)
    {
      while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    // --- writing ------------------------------------------------------------------------

    public static string Write(object value)
    {
      var sb = new StringBuilder();
      WriteValue(sb, value);
      return sb.ToString();
    }

    private static void WriteValue(StringBuilder sb, object v)
    {
      switch (v)
      {
        case null: sb.Append("null"); break;
        case string s: WriteString(sb, s); break;
        case bool b: sb.Append(b ? "true" : "false"); break;
        case Guid g: WriteString(sb, g.ToString()); break;
        case double d: sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture)); break;
        case float f: WriteValue(sb, (double)f); break;
        case int n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
        case long n: sb.Append(n.ToString(CultureInfo.InvariantCulture)); break;
        case IDictionary<string, object> obj:
        {
          sb.Append('{');
          bool first = true;
          foreach (var kv in obj)
          {
            if (!first) sb.Append(',');
            first = false;
            WriteString(sb, kv.Key);
            sb.Append(':');
            WriteValue(sb, kv.Value);
          }
          sb.Append('}');
          break;
        }
        case IEnumerable list:
        {
          sb.Append('[');
          bool first = true;
          foreach (object item in list)
          {
            if (!first) sb.Append(',');
            first = false;
            WriteValue(sb, item);
          }
          sb.Append(']');
          break;
        }
        default: WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); break;
      }
    }

    private static void WriteString(StringBuilder sb, string s)
    {
      sb.Append('"');
      foreach (char c in s)
      {
        switch (c)
        {
          case '"': sb.Append("\\\""); break;
          case '\\': sb.Append("\\\\"); break;
          case '\n': sb.Append("\\n"); break;
          case '\r': sb.Append("\\r"); break;
          case '\t': sb.Append("\\t"); break;
          default:
            if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
            break;
        }
      }
      sb.Append('"');
    }
  }
}
