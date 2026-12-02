// Gorilla – Gorilla Blocks for Rhino
// Copyright (c) 2026 the Gorilla authors
// SPDX-License-Identifier: MPL-2.0
//
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.UI;

namespace Gorilla
{
  /// <summary>"Gorilla Block" page in Rhino's Properties panel.</summary>
  internal sealed class GorillaPropertiesPage : ObjectPropertiesPage
  {
    private GorillaPropertiesControl _control;

    public override string EnglishPageTitle => "Gorilla Block";
    public override object PageControl => _control ?? (_control = new GorillaPropertiesControl(this));
    public override ObjectType SupportedTypes => ObjectType.InstanceReference;
    public override PropertyPageType PageType => PropertyPageType.Custom;

    public override Icon PageIcon(Size sizeInPixels) => Resources.PageIcon(sizeInPixels);

    public override bool ShouldDisplay(ObjectPropertiesPageEventArgs e) =>
      e.Objects != null && e.Objects.Any(GorillaBlockData.IsGorilla);

    public override void UpdatePage(ObjectPropertiesPageEventArgs e)
    {
      var ids = (e.Objects ?? Array.Empty<RhinoObject>()).Where(GorillaBlockData.IsGorilla).Select(o => o.Id).ToList();
      (PageControl as GorillaPropertiesControl)?.Show(e.Document, ids);
    }

    /// <summary>Runs a change while Rhino holds back properties-panel refreshes.</summary>
    public void Modify(Action action) => ModifyPage(_ => action());
  }

  internal static class Resources
  {
    public static System.IO.Stream Open(string name) =>
      typeof(Resources).Assembly.GetManifestResourceStream("Gorilla.EmbeddedResources." + name);

    public static Icon PageIcon(Size size)
    {
      bool dark = false;
      try
      {
        var bg = Eto.Drawing.SystemColors.ControlBackground;
        dark = (bg.R + bg.G + bg.B) / 3f < 0.5f;
      }
      catch { }
      try
      {
        using (var s = Open(dark ? "gorilla-light.ico" : "gorilla.ico"))
          return s == null ? null : new Icon(s, size.Width > 0 ? size : new Size(24, 24));
      }
      catch { return null; }
    }

    public static Eto.Drawing.Bitmap HeaderImage()
    {
      try
      {
        using (var s = Open("gorilla48.png"))
          return s == null ? null : new Eto.Drawing.Bitmap(s);
      }
      catch { return null; }
    }
  }
}
