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
using Eto.Drawing;
using Eto.Forms;
using Rhino;

namespace Gorilla
{
  /// <summary>
  /// Contents of the Gorilla Block properties page: preset picker plus one field per
  /// visible input (number field limited to the slider range, dropdown for value lists,
  /// checkbox for toggles). With several blocks of the same kind selected, a change is
  /// applied to all of them.
  /// </summary>
  internal sealed class GorillaPropertiesControl : Panel
  {
    private const string CustomPreset = "Custom";

    private readonly GorillaPropertiesPage _page;
    private readonly UITimer _debounce = new UITimer { Interval = 0.6 };
    /// <summary>Values the selected block currently shows (to skip no-op commits).</summary>
    private Dictionary<Guid, string> _applied = new Dictionary<Guid, string>();
    private readonly Dictionary<Guid, string> _pending = new Dictionary<Guid, string>();
    private string _pendingPreset;

    private RhinoDoc _doc;
    private List<Guid> _ids = new List<Guid>();
    private GorillaDefinition _def;
    private string _layoutKey;
    private bool _suppress;

    private readonly Dictionary<Guid, Control> _editors = new Dictionary<Guid, Control>();
    private readonly Dictionary<Guid, Label> _curveLabels = new Dictionary<Guid, Label>();
    private DropDown _presetBox;
    private Label _title;
    private Label _status;

    public GorillaPropertiesControl(GorillaPropertiesPage page)
    {
      _page = page;
      Padding = new Padding(6);
      _debounce.Elapsed += (s, e) => { _debounce.Stop(); ApplyPending(); };
    }

    // --- binding to the selection -------------------------------------------------------

    public void Show(RhinoDoc doc, List<Guid> ids)
    {
      if (_debounce.Started) { _debounce.Stop(); ApplyPending(); }

      _doc = doc;
      _ids = ids;
      var blocks = ids.Select(id => GorillaBlockData.Read(doc?.Objects.FindId(id))).Where(d => d != null).ToList();
      var defIds = blocks.Select(b => b.DefinitionId).Distinct().ToList();

      if (blocks.Count == 0) { ShowMessage("No Gorilla Block selected."); return; }
      if (defIds.Count > 1) { ShowMessage("The selected Gorilla Blocks use different settings.\nSelect blocks of one kind to edit them together."); return; }

      _def = GorillaDefinitions.ForBlock(doc, blocks[0]);
      if (_def == null) { ShowMessage("The Gorilla Settings of this block are missing."); return; }

      string key = _def.ToJson(false);
      if (key != _layoutKey) { BuildLayout(); _layoutKey = key; }
      FillValues(blocks[0], blocks.Count);
    }

    private void ShowMessage(string text)
    {
      _layoutKey = null;
      _def = null;
      _editors.Clear();
      Content = new Label { Text = text, Wrap = WrapMode.Word, TextColor = Colors.Gray };
    }

    private void BuildLayout()
    {
      _editors.Clear();
      _curveLabels.Clear();
      var layout = new DynamicLayout { Spacing = new Size(6, 4) };

      var header = new StackLayout
      {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        VerticalContentAlignment = VerticalAlignment.Center,
      };
      var image = Resources.HeaderImage();
      if (image != null) header.Items.Add(new ImageView { Image = image, Size = new Size(24, 24) });
      _title = new Label { Font = SystemFonts.Bold(), Wrap = WrapMode.None };
      header.Items.Add(_title);
      layout.AddRow(header);
      layout.AddRow(new Label
      {
        Text = $"{_def.PlaneMode} plane · {_def.SourceLabel}",
        TextColor = Colors.Gray,
        Font = SystemFonts.Default(SystemFonts.Default().Size - 1),
      });
      layout.AddRow(null as Control);

      var grid = new DynamicLayout { Spacing = new Size(6, 4) };

      if (_def.Presets.Count > 0)
      {
        _presetBox = new DropDown();
        _presetBox.Items.Add(CustomPreset);
        foreach (var p in _def.Presets) _presetBox.Items.Add(p.Name);
        _presetBox.SelectedIndexChanged += (s, e) =>
        {
          if (_suppress) return;
          string name = _presetBox.SelectedIndex <= 0 ? null : _def.Presets[_presetBox.SelectedIndex - 1].Name;
          _pendingPreset = name ?? CustomPreset;
          Schedule(immediate: true);
        };
        grid.AddRow(new Label { Text = "Preset", VerticalAlignment = VerticalAlignment.Center, Font = SystemFonts.Bold() }, _presetBox);
      }
      else _presetBox = null;

      foreach (var input in _def.Inputs.Where(i => i.Visible))
      {
        Control editor = CreateEditor(input);
        _editors[input.Id] = editor;
        string tip = $"{input.GhName}: {input.RangeText}" + (_def.IsPresetInput(input.Id) ? "\nSet by the preset; changing it switches to Custom." : "");
        editor.ToolTip = tip;
        var label = new Label { Text = input.Label + (_def.IsPresetInput(input.Id) ? " •" : ""), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        grid.AddRow(label, editor);
        if (input.Kind == InputKind.Number)
          grid.AddRow(null, new Label { Text = input.RangeText, TextColor = Colors.Gray, Font = SystemFonts.Default(SystemFonts.Default().Size - 1) });
      }
      if (!_def.Inputs.Any(i => i.Visible))
        grid.AddRow(new Label { Text = "No editable inputs. Show inputs in Gorilla Settings.", TextColor = Colors.Gray, Wrap = WrapMode.Word });

      layout.AddRow(grid);
      layout.AddRow(null as Control);

      _status = new Label { TextColor = Colors.Gray, Wrap = WrapMode.Word };
      layout.AddRow(_status);

      var settings = new Button { Text = "Gorilla Settings…" };
      settings.Click += (s, e) => RhinoApp.RunScript("_GorillaSettings", false);
      var gh = new Button { Text = _def.IsPython ? "Script" : "Grasshopper" };
      gh.ToolTip = _def.IsPython ? "Open the Python script of this Gorilla Block" : "Open the Grasshopper file of this Gorilla Block";
      gh.Click += (s, e) => RhinoApp.RunScript("_GorillaOpenGrasshopper", false);
      layout.AddRow(new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { settings, gh } });
      layout.Add(null);

      Content = new Scrollable { Content = layout, Border = BorderType.None, ExpandContentWidth = true };
    }

    private Control CreateEditor(InputSetting input)
    {
      switch (input.Kind)
      {
        case InputKind.Number:
        {
          var stepper = new NumericStepper
          {
            MinValue = input.Min,
            MaxValue = input.Max,
            DecimalPlaces = input.DisplayDecimals,
            MaximumDecimalPlaces = input.DisplayDecimals,
            Increment = input.Increment,
          };
          // Typed values apply on Enter, Tab or clicking elsewhere, not on every keystroke.
          // The up/down arrows (keys or buttons) still update after a short pause.
          bool typing = false;
          void Commit()
          {
            typing = false;
            if (_suppress) return;
            string value = InputSetting.StoreNumber(input.Snap(stepper.Value));
            if (!_pending.ContainsKey(input.Id) && _applied.TryGetValue(input.Id, out string was) && value == was) return; // nothing changed
            _pending[input.Id] = value;
            Schedule(immediate: true);
          }
          stepper.KeyDown += (s, e) =>
          {
            if (e.Key == Keys.Enter) { e.Handled = true; Commit(); return; }
            if (e.Key == Keys.Escape) { typing = false; _pending.Remove(input.Id); FillAgain(); return; }
            if (e.Key == Keys.Up || e.Key == Keys.Down || e.Key == Keys.Tab) return;
            typing = true;
          };
          stepper.LostFocus += (s, e) => { if (typing || _pending.ContainsKey(input.Id)) Commit(); };
          stepper.ValueChanged += (s, e) =>
          {
            if (_suppress) return;
            if (typing)
            {
              if (_status != null) _status.Text = "Press Enter to apply (Esc to cancel)";
              return;
            }
            _pending[input.Id] = InputSetting.StoreNumber(input.Snap(stepper.Value));
            Schedule(immediate: false);
          };
          return stepper;
        }
        case InputKind.Curve:
        case InputKind.Surface:
        {
          var state = new Label { VerticalAlignment = VerticalAlignment.Center, TextColor = Colors.Gray };
          _curveLabels[input.Id] = state;
          string what = input.Kind == InputKind.Surface ? "a surface or polysurface" : "a curve or polyline";
          var pick = new Button { Text = "Pick…", ToolTip = $"Link {what} from the model (Enter there = unlink)" };
          pick.Click += (s, e) =>
          {
            if (_doc == null || _ids.Count == 0) return;
            GorillaLinkCommand.PreferredInput = input.Id;
            _doc.Objects.UnselectAll();
            _doc.Objects.Select(_ids, true);
            RhinoApp.RunScript("_GorillaLink", false);
          };
          return new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, VerticalContentAlignment = VerticalAlignment.Center, Items = { pick, state } };
        }
        case InputKind.List:
        {
          var drop = new DropDown();
          foreach (string item in input.Items) drop.Items.Add(item);
          drop.SelectedIndexChanged += (s, e) =>
          {
            if (_suppress || drop.SelectedIndex < 0) return;
            _pending[input.Id] = input.Items[drop.SelectedIndex];
            Schedule(immediate: true);
          };
          return drop;
        }
        default:
        {
          var check = new CheckBox();
          check.CheckedChanged += (s, e) =>
          {
            if (_suppress) return;
            _pending[input.Id] = check.Checked == true ? "true" : "false";
            Schedule(immediate: true);
          };
          return check;
        }
      }
    }

    private void FillValues(GorillaBlockData data, int count)
    {
      _suppress = true;
      try
      {
        _title.Text = count > 1 ? $"{_def.Name}  ({count} blocks)" : _def.Name;
        if (_presetBox != null)
        {
          var preset = _def.Preset(data.Preset);
          _presetBox.SelectedIndex = preset == null ? 0 : _def.Presets.IndexOf(preset) + 1;
        }
        var values = data.Resolve(_def);
        _applied = values;
        foreach (var input in _def.Inputs.Where(i => i.Visible))
        {
          if (!_editors.TryGetValue(input.Id, out Control editor)) continue;
          string v = values[input.Id];
          switch (editor)
          {
            case NumericStepper n: n.Value = input.ToNumber(v); break;
            case DropDown d: d.SelectedIndex = input.Items.IndexOf(v); break;
            case CheckBox c: c.Checked = input.ToBool(v); break;
          }
          if (_curveLabels.TryGetValue(input.Id, out Label state))
          {
            bool linked = Guid.TryParse(v, out Guid cid) && _doc?.Objects.FindId(cid) != null;
            state.Text = linked ? (count > 1 ? "linked (first block)" : "linked")
                       : data.LinkedShapes.ContainsKey(input.Id) ? $"{Links.Noun(input.Kind)} deleted – last shape kept"
                       : "not linked – Grasshopper preview";
          }
        }
      }
      finally { _suppress = false; }
    }

    /// <summary>Shows the block's current values again (Esc while typing).</summary>
    private void FillAgain()
    {
      var first = _ids.Select(id => GorillaBlockData.Read(_doc?.Objects.FindId(id))).FirstOrDefault(d => d != null);
      if (first != null && _def != null) FillValues(first, _ids.Count);
      if (_status != null) _status.Text = string.Empty;
    }

    // --- applying ---------------------------------------------------------------------

    private void Schedule(bool immediate)
    {
      if (_status != null) _status.Text = "Updating…";
      _debounce.Stop();
      if (immediate) ApplyPending();
      else _debounce.Start();
    }

    private void ApplyPending()
    {
      if (_doc == null || _def == null || (_pending.Count == 0 && _pendingPreset == null)) return;

      var values = new Dictionary<Guid, string>(_pending);
      string preset = _pendingPreset;
      _pending.Clear();
      _pendingPreset = null;

      var errors = new List<string>();
      var newIds = new List<Guid>();
      RhinoDoc doc = _doc;
      List<Guid> ids = _ids.ToList();

      _page.Modify(() =>
      {
        foreach (Guid id in ids)
        {
          Guid result = GorillaService.Rebuild(doc, id, (def, data) =>
          {
            if (preset != null) data.SetPreset(def, preset == CustomPreset ? null : preset);
            foreach (var kv in values)
            {
              var input = def.Input(kv.Key);
              if (input != null) data.SetValue(def, kv.Key, input.Normalize(kv.Value));
            }
          }, out string error);
          if (result == Guid.Empty) errors.Add(error);
          else newIds.Add(result);
        }
      });

      _ids = newIds;
      if (_status != null)
        _status.Text = errors.Count == 0 ? string.Empty : string.Join("\n", errors.Distinct());

      // Show the values as they were applied (snapped, preset switched to Custom, ...).
      var first = newIds.Select(id => GorillaBlockData.Read(doc.Objects.FindId(id))).FirstOrDefault(d => d != null);
      if (first != null)
      {
        var def = GorillaDefinitions.Find(doc, first.DefinitionId);
        if (def != null && def.ToJson(false) == _layoutKey) { _def = def; FillValues(first, newIds.Count); }
        else Show(doc, newIds);
      }
    }
  }
}
