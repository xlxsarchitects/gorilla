// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;

namespace Gorilla
{
  /// <summary>The Gorilla Settings stored in a Rhino document (saved with the .3dm).</summary>
  internal static class GorillaDefinitions
  {
    private const string Section = "Gorilla.Definitions";

    public static List<GorillaDefinition> All(RhinoDoc doc)
    {
      var list = new List<GorillaDefinition>();
      string[] names = doc?.Strings.GetEntryNames(Section);
      if (names == null) return list;
      foreach (string entry in names)
      {
        var def = GorillaDefinition.FromJson(doc.Strings.GetValue(Section, entry));
        if (def != null) list.Add(def);
      }
      return list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static GorillaDefinition Find(RhinoDoc doc, Guid id)
    {
      if (doc == null || id == Guid.Empty) return null;
      return GorillaDefinition.FromJson(doc.Strings.GetValue(Section, id.ToString()));
    }

    public static void Save(RhinoDoc doc, GorillaDefinition def)
    {
      def.Repair();
      doc.Strings.SetString(Section, def.Id.ToString(), def.ToJson(false));
    }

    public static void Delete(RhinoDoc doc, Guid id) => doc.Strings.Delete(Section, id.ToString());

    /// <summary>
    /// The definition a block refers to. If the document doesn't have it (block pasted
    /// or imported from another file), it is restored from the copy the block carries.
    /// </summary>
    public static GorillaDefinition ForBlock(RhinoDoc doc, GorillaBlockData data)
    {
      if (data == null) return null;
      var def = Find(doc, data.DefinitionId);
      if (def != null) return def;
      def = GorillaDefinition.FromJson(data.DefinitionSnapshot);
      if (def == null) return null;
      def.Id = data.DefinitionId;
      Save(doc, def);
      RhinoApp.WriteLine($"Gorilla: restored settings '{def.Name}' from a pasted/imported Gorilla Block.");
      return def;
    }

    public static string UniqueName(RhinoDoc doc, string wanted, Guid except)
    {
      var taken = new HashSet<string>(All(doc).Where(d => d.Id != except).Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
      if (!taken.Contains(wanted)) return wanted;
      for (int i = 2; ; i++)
        if (!taken.Contains($"{wanted} {i}")) return $"{wanted} {i}";
    }
  }
}
