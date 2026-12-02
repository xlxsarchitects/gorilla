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
using System.Runtime.Serialization;

namespace Gorilla
{
  internal enum InputKind { Number, List, Toggle, Curve, Surface }
  internal enum NumberType { Float, Integer, Even, Odd }

  /// <summary>
  /// One Grasshopper input (number slider, value list or boolean toggle) as configured
  /// in Gorilla Settings. Holds the user's configuration (display name, visibility,
  /// default) and a cached copy of the Grasshopper metadata (range, items) so the
  /// Properties panel never needs to load Grasshopper just to show the fields.
  ///
  /// Values are stored as strings: numbers in invariant culture, list items by name,
  /// toggles as "true"/"false".
  /// </summary>
  [DataContract]
  internal sealed class InputSetting
  {
    // --- identity / configuration --------------------------------------------------
    [DataMember(Order = 0)] public Guid Id { get; set; }               // InstanceGuid in the .gh
    [DataMember(Order = 1)] public string GhName { get; set; }          // nickname in the .gh
    [DataMember(Order = 2)] public string DisplayName { get; set; }
    [DataMember(Order = 3)] public bool Visible { get; set; } = true;
    [DataMember(Order = 4)] public string Default { get; set; }         // null = Grasshopper's value

    // --- cached Grasshopper metadata -------------------------------------------------
    [DataMember(Order = 10)] public string KindName { get; set; } = nameof(InputKind.Number);
    [DataMember(Order = 11)] public string NumberTypeName { get; set; } = nameof(NumberType.Float);
    [DataMember(Order = 12)] public double Min { get; set; }
    [DataMember(Order = 13)] public double Max { get; set; } = 1;
    [DataMember(Order = 14)] public int Decimals { get; set; } = 2;
    [DataMember(Order = 15)] public List<string> Items { get; set; } = new List<string>();
    [DataMember(Order = 16)] public string GhDefault { get; set; }

    public InputKind Kind
    {
      get => Enum.TryParse(KindName, out InputKind k) ? k : InputKind.Number;
      set => KindName = value.ToString();
    }

    public NumberType NumberType
    {
      get => Enum.TryParse(NumberTypeName, out NumberType t) ? t : NumberType.Float;
      set => NumberTypeName = value.ToString();
    }

    /// <summary>Curve and surface inputs link geometry from the Rhino model.</summary>
    public bool IsLinked => Kind == InputKind.Curve || Kind == InputKind.Surface;

    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? GhName : DisplayName;

    /// <summary>Default for new blocks and value for hidden inputs.</summary>
    public string EffectiveDefault => Normalize(Default ?? GhDefault);

    // --- numbers ----------------------------------------------------------------------
    public int DisplayDecimals => NumberType == NumberType.Float ? Math.Max(0, Decimals) : 0;

    public double Increment
    {
      get
      {
        switch (NumberType)
        {
          case NumberType.Integer: return 1.0;
          case NumberType.Even:
          case NumberType.Odd: return 2.0;
          default: return Math.Pow(10, -Math.Max(0, Decimals));
        }
      }
    }

    public double Snap(double v)
    {
      if (double.IsNaN(v) || double.IsInfinity(v)) v = Min;
      v = Clamp(v);
      switch (NumberType)
      {
        case NumberType.Integer: v = Math.Round(v); break;
        case NumberType.Even: v = Math.Round(v / 2.0) * 2.0; break;
        case NumberType.Odd: v = Math.Round((v - 1.0) / 2.0) * 2.0 + 1.0; break;
        default: v = Math.Round(v, Math.Max(0, Math.Min(15, Decimals))); break;
      }
      if (NumberType != NumberType.Float)
      {
        if (v > Max) v -= Increment;
        if (v < Min) v += Increment;
      }
      return Clamp(v);
    }

    private double Clamp(double v) => Math.Max(Min, Math.Min(Max, v));

    public static bool TryParseStored(string s, out double v) =>
      double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    public static string StoreNumber(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    public double ToNumber(string stored) =>
      TryParseStored(Normalize(stored), out double v) ? v : Min;

    public bool ToBool(string stored) =>
      string.Equals(Normalize(stored), "true", StringComparison.OrdinalIgnoreCase);

    // --- normalising ------------------------------------------------------------------

    /// <summary>Turns any stored value into a valid stored value for this input.</summary>
    public string Normalize(string stored)
    {
      switch (Kind)
      {
        case InputKind.Number:
          if (!TryParseStored(stored, out double v))
            v = TryParseStored(GhDefault, out double d) ? d : Min;
          return StoreNumber(Snap(v));

        case InputKind.List:
          if (stored != null && Items.Contains(stored)) return stored;
          if (stored != null)
          {
            string ci = Items.FirstOrDefault(i => string.Equals(i, stored, StringComparison.OrdinalIgnoreCase));
            if (ci != null) return ci;
          }
          if (GhDefault != null && Items.Contains(GhDefault)) return GhDefault;
          return Items.FirstOrDefault() ?? string.Empty;

        case InputKind.Curve:
        case InputKind.Surface:
          // Id of the linked curve/surface object in the Rhino model; empty = not linked.
          return Guid.TryParse(stored, out Guid id) && id != Guid.Empty ? id.ToString() : string.Empty;

        default:
          if (bool.TryParse(stored, out bool b)) return b ? "true" : "false";
          return bool.TryParse(GhDefault, out bool gb) && gb ? "true" : "false";
      }
    }

    /// <summary>Text the user typed (current culture) → stored value, or null if invalid.</summary>
    public string FromUser(string text)
    {
      text = (text ?? string.Empty).Trim();
      if (text.Length == 0) return null;
      switch (Kind)
      {
        case InputKind.Number:
          if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v) ||
              double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            return StoreNumber(Snap(v));
          return null;
        case InputKind.List:
          string item = Items.FirstOrDefault(i => string.Equals(i, text, StringComparison.OrdinalIgnoreCase));
          return item;
        case InputKind.Curve:
        case InputKind.Surface:
          return null; // linked by picking in the model, not typed
        default:
          string t = text.ToLowerInvariant();
          if (t == "true" || t == "yes" || t == "1" || t == "ja" || t == "on") return "true";
          if (t == "false" || t == "no" || t == "0" || t == "nee" || t == "off") return "false";
          return null;
      }
    }

    /// <summary>Stored value → text for the user (current culture).</summary>
    public string ToUser(string stored)
    {
      if (stored == null) return string.Empty;
      if (Kind == InputKind.Number && TryParseStored(stored, out double v))
        return v.ToString("F" + DisplayDecimals, CultureInfo.CurrentCulture);
      return stored;
    }

    public string RangeText
    {
      get
      {
        switch (Kind)
        {
          case InputKind.Number:
            string hint = NumberType == NumberType.Float ? "" : " (" + NumberType.ToString().ToLowerInvariant() + ")";
            return $"{ToUser(StoreNumber(Min))} – {ToUser(StoreNumber(Max))}{hint}";
          case InputKind.List:
            return string.Join(" | ", Items);
          case InputKind.Curve:
            return "curve from the model";
          case InputKind.Surface:
            return "surface from the model";
          default:
            return "true / false";
        }
      }
    }
  }
}
