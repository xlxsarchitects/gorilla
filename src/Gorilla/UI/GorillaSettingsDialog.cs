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
using Eto.Drawing;
using Eto.Forms;
using Rhino;

namespace Gorilla
{
  /// <summary>
  /// Gorilla Settings: manages the Gorilla definitions of a document, the step between
  /// a Gorilla Block and its Grasshopper file.
  ///   General  – name, .gh file, plane mode
  ///   Inputs   – show/hide, display name, default, order, which inputs presets drive
  ///   Outputs  – on/off and layer per Gorilla Output
  ///   Presets  – named value combinations (e.g. standard door sizes)
  /// Works on copies; OK saves them and updates every affected block.
  /// </summary>
  internal sealed class GorillaSettingsDialog : Dialog<bool>
  {
    private readonly RhinoDoc _doc;
    private readonly List<GorillaDefinition> _defs;
    private readonly HashSet<Guid> _deleted = new HashSet<Guid>();
    private readonly Dictionary<Guid, string> _original;
    private GorillaDefinition _current;
    private bool _loading;

    private readonly ListBox _list = new ListBox { Width = 190 };
    private readonly TextBox _name = new TextBox();
    private readonly Label _ghFile = new Label { Wrap = WrapMode.Word };
    private readonly RadioButtonList _planeMode = new RadioButtonList { Orientation = Orientation.Vertical, Spacing = new Size(0, 6) };
    private readonly GridView _inputs = new GridView { ShowHeader = true, AllowMultipleSelection = false, Height = 260 };
    private readonly GridView _outputs = new GridView { ShowHeader = true, Height = 260 };
    private readonly GridView _presets = new GridView { ShowHeader = true, Height = 230 };
    private readonly Label _presetHint = new Label { Wrap = WrapMode.Word, TextColor = Colors.Gray };
    private readonly TabControl _tabs = new TabControl();
    private readonly Control _editor;

    /// <summary>Ids of definitions that changed (their blocks must be rebuilt).</summary>
    public List<Guid> Changed { get; } = new List<Guid>();

    public GorillaSettingsDialog(RhinoDoc doc, Guid select)
    {
      _doc = doc;
      _defs = GorillaDefinitions.All(doc);
      _original = _defs.ToDictionary(d => d.Id, d => d.ToJson(false));

      Title = "Gorilla Settings";
      Padding = new Padding(10);
      Resizable = true;
      MinimumSize = new Size(820, 520);
      Icon = LoadIcon();

      // ---- left: definitions -------------------------------------------------------
      _list.SelectedIndexChanged += (s, e) => SelectDefinition(_list.SelectedIndex >= 0 ? _defs[_list.SelectedIndex] : null);

      var newButton = new Button { Text = "New…", ToolTip = "New Gorilla Settings from a Grasshopper file" };
      newButton.Click += (s, e) => NewFromGh();
      var importButton = new Button { Text = "Import…", ToolTip = "Import a .gorilla file" };
      importButton.Click += (s, e) => ImportFile();
      var exportButton = new Button { Text = "Export…", ToolTip = "Save these settings as a .gorilla file to reuse in other projects" };
      exportButton.Click += (s, e) => ExportFile();
      var deleteButton = new Button { Text = "Delete" };
      deleteButton.Click += (s, e) => DeleteCurrent();

      var left = new TableLayout
      {
        Spacing = new Size(4, 4),
        Rows =
        {
          new Label { Text = "Gorilla definitions", Font = SystemFonts.Bold() },
          new TableRow(_list) { ScaleHeight = true },
          new TableLayout { Spacing = new Size(4, 4), Rows = { new TableRow(newButton, importButton), new TableRow(exportButton, deleteButton) } },
        },
      };

      // ---- right: editor -------------------------------------------------------------
      _tabs.Pages.Add(new TabPage { Text = "General", Content = BuildGeneral(), Padding = new Padding(8) });
      _tabs.Pages.Add(new TabPage { Text = "Inputs", Content = BuildInputs(), Padding = new Padding(8) });
      _tabs.Pages.Add(new TabPage { Text = "Outputs", Content = BuildOutputs(), Padding = new Padding(8) });
      _tabs.Pages.Add(new TabPage { Text = "Presets", Content = BuildPresets(), Padding = new Padding(8) });
      _tabs.SelectedIndexChanged += (s, e) => { if (_tabs.SelectedIndex == 3) RefreshPresetColumns(); };
      _editor = _tabs;

      DefaultButton = new Button { Text = "OK" };
      DefaultButton.Click += (s, e) => { if (Commit()) Close(true); };
      AbortButton = new Button { Text = "Cancel" };
      AbortButton.Click += (s, e) => Close(false);

      Content = new TableLayout
      {
        Spacing = new Size(10, 10),
        Rows =
        {
          new TableRow(left, new TableCell(_tabs, true)) { ScaleHeight = true },
          new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(null, DefaultButton, AbortButton) } },
        },
      };

      RefreshList(_defs.FirstOrDefault(d => d.Id == select) ?? _defs.FirstOrDefault());
    }

    private static Icon LoadIcon()
    {
      try
      {
        using (var s = Resources.Open("gorilla.ico"))
          return s == null ? null : new Icon(s);
      }
      catch { return null; }
    }

    // ---- General tab ---------------------------------------------------------------------

    private Control BuildGeneral()
    {
      _name.TextChanged += (s, e) =>
      {
        if (_loading || _current == null) return;
        _current.Name = _name.Text;
        int i = _list.SelectedIndex;
        if (i >= 0) { _loading = true; ((ListItem)_list.Items[i]).Text = _name.Text; _list.Invalidate(); _loading = false; }
      };

      var browse = new Button { Text = "Change…" };
      browse.Click += (s, e) =>
      {
        if (_current == null) return;
        string path = PickGhFile();
        if (path == null) return;
        _current.SetGhPath(path, _doc);
        Reload();
      };
      var reload = new Button { Text = "Reload", ToolTip = "Read inputs and outputs from the Grasshopper file again" };
      reload.Click += (s, e) => Reload();
      var open = new Button { Text = "Open in Grasshopper" };
      open.Click += (s, e) =>
      {
        string p = _current?.ResolveGhPath(_doc);
        if (p != null) RhinoApp.RunScript($"_-Grasshopper _Document _Open \"{p}\" _Enter", false);
      };

      _planeMode.Items.Add("Block plane – generate at the world origin, then place it with the block (fast; moving needs no re-run)");
      _planeMode.Items.Add("World plane – generate in place at the block's position (re-runs when the block is moved)");
      _planeMode.SelectedIndexChanged += (s, e) =>
      {
        if (_loading || _current == null) return;
        _current.PlaneMode = _planeMode.SelectedIndex == 1 ? PlaneMode.World : PlaneMode.Block;
      };

      var layout = new DynamicLayout { Spacing = new Size(8, 8) };
      layout.AddRow(new Label { Text = "Name", VerticalAlignment = VerticalAlignment.Center }, _name);
      layout.AddRow(new Label { Text = "Grasshopper file" }, _ghFile);
      layout.AddRow(null, new StackLayout { Orientation = Orientation.Horizontal, Spacing = 6, Items = { browse, reload, open } });
      layout.AddRow(new Label { Text = "Gorilla Plane" }, _planeMode);
      layout.AddRow(null, new Label
      {
        Text = "The Gorilla Plane component in Grasshopper receives World XY (Block plane) or the block's own plane (World plane).",
        TextColor = Colors.Gray, Wrap = WrapMode.Word,
      });
      layout.Add(null);
      return layout;
    }

    // ---- Inputs tab --------------------------------------------------------------------

    private Control BuildInputs()
    {
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Show",
        Editable = true,
        Width = 50,
        DataCell = new CheckBoxCell { Binding = Binding.Delegate<InputSetting, bool?>(i => i.Visible, (i, v) => i.Visible = v == true) },
      });
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Grasshopper",
        Width = 120,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<InputSetting, string>(i => i.GhName) },
      });
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Display name",
        Editable = true,
        Width = 130,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<InputSetting, string>(i => i.Label, (i, v) => i.DisplayName = v) },
      });
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Range / items",
        Width = 170,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<InputSetting, string>(i => i.RangeText) },
      });
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Default",
        Editable = true,
        Width = 90,
        DataCell = new TextBoxCell
        {
          Binding = Binding.Delegate<InputSetting, string>(
            i => i.ToUser(i.EffectiveDefault),
            (i, v) => { string stored = i.FromUser(v); if (stored != null) i.Default = stored == i.Normalize(i.GhDefault) ? null : stored; }),
        },
      });
      _inputs.Columns.Add(new GridColumn
      {
        HeaderText = "Preset",
        Editable = true,
        Width = 55,
        DataCell = new CheckBoxCell
        {
          Binding = Binding.Delegate<InputSetting, bool?>(
            i => _current?.IsPresetInput(i.Id) == true,
            (i, v) =>
            {
              if (_current == null || i.IsLinked) return;
              _current.PresetInputs.Remove(i.Id);
              if (v == true) _current.PresetInputs.Add(i.Id);
            }),
        },
      });

      var up = new Button { Text = "Move up" };
      up.Click += (s, e) => MoveInput(-1);
      var down = new Button { Text = "Move down" };
      down.Click += (s, e) => MoveInput(+1);

      return new TableLayout
      {
        Spacing = new Size(6, 6),
        Rows =
        {
          new TableRow(_inputs) { ScaleHeight = true },
          new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(up, down, null) } },
          new Label
          {
            Text = "Show: appears in the Properties panel. Hidden inputs always use their Default.\n" +
                   "Preset: the input is set by presets (e.g. Width and Height for standard door sizes). " +
                   "Number defaults are clamped to the slider range; list defaults must be one of the items.",
            TextColor = Colors.Gray, Wrap = WrapMode.Word,
          },
        },
      };
    }

    private void MoveInput(int delta)
    {
      if (_current == null || !(_inputs.SelectedItem is InputSetting item)) return;
      int i = _current.Inputs.IndexOf(item), j = i + delta;
      if (i < 0 || j < 0 || j >= _current.Inputs.Count) return;
      _current.Inputs.RemoveAt(i);
      _current.Inputs.Insert(j, item);
      _inputs.DataStore = _current.Inputs.ToList();
      _inputs.SelectedRow = j;
    }

    // ---- Outputs tab -------------------------------------------------------------------

    private Control BuildOutputs()
    {
      _outputs.Columns.Add(new GridColumn
      {
        HeaderText = "On",
        Editable = true,
        Width = 40,
        DataCell = new CheckBoxCell { Binding = Binding.Delegate<OutputSetting, bool?>(o => o.Enabled, (o, v) => o.Enabled = v == true) },
      });
      _outputs.Columns.Add(new GridColumn
      {
        HeaderText = "Gorilla Output",
        Width = 160,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<OutputSetting, string>(o => o.Name) },
      });
      _outputs.Columns.Add(new GridColumn
      {
        HeaderText = "Layer (empty = from Grasshopper)",
        Editable = true,
        Width = 280,
        DataCell = new TextBoxCell { Binding = Binding.Delegate<OutputSetting, string>(o => o.Layer ?? "", (o, v) => o.Layer = string.IsNullOrWhiteSpace(v) ? null : v.Trim()) },
      });

      return new TableLayout
      {
        Spacing = new Size(6, 6),
        Rows =
        {
          new TableRow(_outputs) { ScaleHeight = true },
          new Label
          {
            Text = "Each Gorilla Output component is listed by its nickname. Switch outputs off to leave them out of the block, " +
                   "or put everything from an output on one layer (full path, e.g. Doors::Frame; created when missing). " +
                   "Without a layer, layers and other attributes set in Grasshopper (Model Objects) are kept.",
            TextColor = Colors.Gray, Wrap = WrapMode.Word,
          },
        },
      };
    }

    // ---- Presets tab -------------------------------------------------------------------

    private Control BuildPresets()
    {
      var add = new Button { Text = "Add" };
      add.Click += (s, e) => AddPreset(null);
      var dup = new Button { Text = "Duplicate" };
      dup.Click += (s, e) => AddPreset(_presets.SelectedItem as PresetSetting);
      var remove = new Button { Text = "Remove" };
      remove.Click += (s, e) =>
      {
        if (_current == null || !(_presets.SelectedItem is PresetSetting p)) return;
        _current.Presets.Remove(p);
        _presets.DataStore = _current.Presets.ToList();
      };
      var up = new Button { Text = "Move up" };
      up.Click += (s, e) => MovePreset(-1);
      var down = new Button { Text = "Move down" };
      down.Click += (s, e) => MovePreset(+1);

      return new TableLayout
      {
        Spacing = new Size(6, 6),
        Rows =
        {
          _presetHint,
          new TableRow(_presets) { ScaleHeight = true },
          new TableLayout { Spacing = new Size(6, 0), Rows = { new TableRow(add, dup, remove, null, up, down) } },
        },
      };
    }

    private void AddPreset(PresetSetting from)
    {
      if (_current == null) return;
      if (_current.PresetInputs.Count == 0)
      {
        MessageBox.Show(this, "First tick 'Preset' for the inputs presets should set (Inputs tab).", "Gorilla", MessageBoxType.Information);
        return;
      }
      var p = new PresetSetting { Name = UniquePresetName(from?.Name ?? "Preset") };
      foreach (Guid id in _current.PresetInputs)
        p.Set(id, from?.Get(id) ?? _current.Input(id)?.EffectiveDefault);
      _current.Presets.Add(p);
      _presets.DataStore = _current.Presets.ToList();
      _presets.SelectedRow = _current.Presets.Count - 1;
    }

    private void MovePreset(int delta)
    {
      if (_current == null || !(_presets.SelectedItem is PresetSetting p)) return;
      int i = _current.Presets.IndexOf(p), j = i + delta;
      if (i < 0 || j < 0 || j >= _current.Presets.Count) return;
      _current.Presets.RemoveAt(i);
      _current.Presets.Insert(j, p);
      _presets.DataStore = _current.Presets.ToList();
      _presets.SelectedRow = j;
    }

    private string UniquePresetName(string wanted)
    {
      var taken = new HashSet<string>(_current.Presets.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
      if (!taken.Contains(wanted)) return wanted;
      for (int i = 2; ; i++) if (!taken.Contains($"{wanted} {i}")) return $"{wanted} {i}";
    }

    private void RefreshPresetColumns()
    {
      _presets.Columns.Clear();
      if (_current == null) { _presets.DataStore = null; return; }

      _presets.Columns.Add(new GridColumn
      {
        HeaderText = "Preset name",
        Editable = true,
        Width = 150,
        DataCell = new TextBoxCell
        {
          Binding = Binding.Delegate<PresetSetting, string>(p => p.Name, (p, v) =>
          {
            v = (v ?? "").Trim();
            if (v.Length > 0 && !_current.Presets.Any(o => o != p && string.Equals(o.Name, v, StringComparison.OrdinalIgnoreCase))) p.Name = v;
          }),
        },
      });

      foreach (Guid id in _current.PresetInputs.ToList())
      {
        var input = _current.Input(id);
        if (input == null || input.IsLinked) continue;
        Guid key = id;
        Cell cell;
        switch (input.Kind)
        {
          case InputKind.List:
            cell = new ComboBoxCell
            {
              DataStore = input.Items.Cast<object>().ToList(),
              Binding = Binding.Delegate<PresetSetting, object>(p => input.Normalize(p.Get(key)), (p, v) => p.Set(key, input.Normalize(v as string))),
            };
            break;
          case InputKind.Toggle:
            cell = new CheckBoxCell
            {
              Binding = Binding.Delegate<PresetSetting, bool?>(p => input.ToBool(p.Get(key)), (p, v) => p.Set(key, v == true ? "true" : "false")),
            };
            break;
          default:
            cell = new TextBoxCell
            {
              Binding = Binding.Delegate<PresetSetting, string>(
                p => input.ToUser(input.Normalize(p.Get(key))),
                (p, v) => { string stored = input.FromUser(v); if (stored != null) p.Set(key, stored); }),
            };
            break;
        }
        _presets.Columns.Add(new GridColumn
        {
          HeaderText = input.Kind == InputKind.Number ? $"{input.Label} ({input.RangeText})" : input.Label,
          Editable = true,
          Width = 140,
          DataCell = cell,
        });
      }

      _presetHint.Text = _current.PresetInputs.Count == 0
        ? "No preset inputs yet. On the Inputs tab, tick 'Preset' for the inputs a preset should set (e.g. Width and Height)."
        : "Each row is a preset that blocks can pick in the Properties panel. Changing a preset here updates all blocks that use it.";
      _presets.DataStore = _current.Presets.ToList();
    }

    // ---- selection / list ----------------------------------------------------------------

    private void RefreshList(GorillaDefinition select)
    {
      _loading = true;
      _list.Items.Clear();
      foreach (var d in _defs) _list.Items.Add(new ListItem { Text = d.Name, Key = d.Id.ToString() });
      _loading = false;
      int index = select == null ? -1 : _defs.IndexOf(select);
      _list.SelectedIndex = index;
      if (index < 0) SelectDefinition(null);
    }

    private void SelectDefinition(GorillaDefinition def)
    {
      if (_loading) return;
      _current = def;
      _editor.Enabled = def != null;
      _loading = true;
      try
      {
        _name.Text = def?.Name ?? "";
        _ghFile.Text = def == null ? "" : (def.ResolveGhPath(_doc) ?? def.GhPath + "  (not found)");
        _planeMode.SelectedIndex = def == null ? -1 : (def.PlaneMode == PlaneMode.World ? 1 : 0);
        _inputs.DataStore = def?.Inputs.ToList();
        _outputs.DataStore = def?.Outputs.ToList();
        RefreshPresetColumns();
      }
      finally { _loading = false; }
    }

    private void Reload()
    {
      if (_current == null) return;
      if (!GorillaService.SyncWithGrasshopper(_doc, _current, out string error))
        MessageBox.Show(this, error, "Gorilla", MessageBoxType.Warning);
      SelectDefinition(_current);
    }

    private string PickGhFile()
    {
      var fd = new Rhino.UI.OpenFileDialog
      {
        Title = "Choose the Grasshopper definition",
        Filter = "Grasshopper files (*.gh;*.ghx)|*.gh;*.ghx",
      };
      return fd.ShowOpenDialog() ? fd.FileName : null;
    }

    private void NewFromGh()
    {
      string path = PickGhFile();
      if (path == null) return;
      var def = new GorillaDefinition { Name = Path.GetFileNameWithoutExtension(path) };
      def.Name = UniqueName(def.Name, def.Id);
      def.SetGhPath(path, _doc);
      if (!GorillaService.SyncWithGrasshopper(_doc, def, out string error))
      {
        MessageBox.Show(this, error, "Gorilla", MessageBoxType.Warning);
        return;
      }
      _defs.Add(def);
      RefreshList(def);
    }

    private void ImportFile()
    {
      var fd = new Rhino.UI.OpenFileDialog { Title = "Import Gorilla Settings", Filter = "Gorilla Settings (*.gorilla)|*.gorilla" };
      if (!fd.ShowOpenDialog()) return;
      GorillaDefinition def;
      try { def = GorillaDefinition.FromJson(File.ReadAllText(fd.FileName)); }
      catch (Exception ex) { MessageBox.Show(this, ex.Message, "Gorilla", MessageBoxType.Error); return; }
      if (def == null) { MessageBox.Show(this, "Not a valid .gorilla file.", "Gorilla", MessageBoxType.Error); return; }

      if (_defs.Any(d => d.Id == def.Id) || GorillaDefinitions.Find(_doc, def.Id) != null) def.Id = Guid.NewGuid();
      def.Name = UniqueName(def.Name, def.Id);
      if (def.ResolveGhPath(_doc) == null && !string.IsNullOrEmpty(def.GhPath))
      {
        string nextTo = Path.Combine(Path.GetDirectoryName(fd.FileName) ?? "", Path.GetFileName(def.GhPath));
        if (File.Exists(nextTo)) def.SetGhPath(nextTo, _doc);
      }
      _defs.Add(def);
      RefreshList(def);
    }

    private void ExportFile()
    {
      if (_current == null) return;
      var fd = new Rhino.UI.SaveFileDialog
      {
        Title = "Export Gorilla Settings",
        Filter = "Gorilla Settings (*.gorilla)|*.gorilla",
        FileName = _current.Name + ".gorilla",
      };
      if (!fd.ShowSaveDialog()) return;
      try
      {
        var copy = _current.Clone();
        copy.Normalize();
        File.WriteAllText(fd.FileName, copy.ToJson(true));
      }
      catch (Exception ex) { MessageBox.Show(this, ex.Message, "Gorilla", MessageBoxType.Error); }
    }

    private void DeleteCurrent()
    {
      if (_current == null) return;
      int used = GorillaService.AllBlocks(_doc).Count(o => GorillaBlockData.Read(o)?.DefinitionId == _current.Id);
      if (used > 0)
      {
        MessageBox.Show(this, $"'{_current.Name}' is used by {used} Gorilla Block(s). Delete those blocks first.", "Gorilla", MessageBoxType.Warning);
        return;
      }
      _deleted.Add(_current.Id);
      _defs.Remove(_current);
      RefreshList(_defs.FirstOrDefault());
    }

    private string UniqueName(string wanted, Guid except)
    {
      var taken = new HashSet<string>(_defs.Where(d => d.Id != except).Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
      if (!taken.Contains(wanted)) return wanted;
      for (int i = 2; ; i++) if (!taken.Contains($"{wanted} {i}")) return $"{wanted} {i}";
    }

    // ---- saving --------------------------------------------------------------------------

    private bool Commit()
    {
      foreach (var d in _defs)
      {
        if (string.IsNullOrWhiteSpace(d.Name)) d.Name = Path.GetFileNameWithoutExtension(d.GhPath ?? "Gorilla Block");
        d.Name = UniqueName(d.Name.Trim(), d.Id);
        d.Normalize();
      }
      foreach (Guid id in _deleted) GorillaDefinitions.Delete(_doc, id);
      foreach (var d in _defs)
      {
        string json = d.ToJson(false);
        if (_original.TryGetValue(d.Id, out string before) && before == json) continue;
        GorillaDefinitions.Save(_doc, d);
        if (_original.ContainsKey(d.Id)) Changed.Add(d.Id);
      }
      return true;
    }
  }
}
