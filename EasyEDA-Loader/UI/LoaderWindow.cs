using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DevExpress.Utils;
using DevExpress.Xpf.Core;
using DevExpress.Xpf.Editors;
using DevExpress.Xpf.Editors.Settings;
using DevExpress.Xpf.Grid;
using Microsoft.Win32;

namespace EasyEDA_Loader {
  /// <summary>
  /// The part search dialog. Built in code (no XAML) so the plugin compiles with the plain .NET
  /// SDK. Two search modes share one results grid and one preview panel:
  ///  * Part number / keyword: EasyEDA search, as in the original loader.
  ///  * Resistors and capacitors: JLCPCB parametric search with filters like jlcpcb.com/parts.
  /// </summary>
  public sealed class LoaderWindow : Window {
    private static readonly string[] Packages = { "Any", "01005", "0201", "0402", "0603", "0805", "1206", "1210", "1812", "2010", "2512" };
    private static readonly string[] Tolerances = { "Any", "±0.1%", "±0.5%", "±1%", "±2%", "±5%", "±10%", "±20%" };
    private static readonly string[] Voltages = { "Any", "4V", "6.3V", "10V", "16V", "25V", "35V", "50V", "100V", "200V", "250V", "500V", "1kV" };
    private static readonly string[] Dielectrics = { "Any", "C0G", "X5R", "X7R", "X6S", "X7S", "X8R", "Y5V" };
    private static readonly string[] Powers = { "Any", "31.25mW", "50mW", "62.5mW", "100mW", "125mW", "250mW", "500mW", "1W" };
    private static readonly string[] TempCoefficients = { "Any", "±5ppm/℃", "±10ppm/℃", "±25ppm/℃", "±50ppm/℃", "±100ppm/℃", "±200ppm/℃" };

    private const int MaxParametricResults = 200;

    private readonly EasyedaApi _easyeda = new EasyedaApi();
    private readonly JlcpcbApi _jlcpcb = new JlcpcbApi();
    private readonly ObservableCollection<ResultRow> _rows = new ObservableCollection<ResultRow>();
    private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
    private CancellationTokenSource _previewCts = new CancellationTokenSource();

    // Controls
    private readonly TextEdit _keywordBox = new TextEdit { Height = 24, NullText = "LCSC number (C2040), MPN or keyword" };
    private readonly ComboBoxEdit _family = Combo(new[] { "Resistors (chip SMD)", "Capacitors (MLCC SMD)" }, 160);
    private readonly TextEdit _valueBox = new TextEdit { Height = 24, Width = 90, NullText = "10k / 100nF" };
    private readonly ComboBoxEdit _package = Combo(Packages, 80);
    private readonly ComboBoxEdit _tolerance = Combo(Tolerances, 80);
    private readonly ComboBoxEdit _rating = Combo(Powers, 90);
    private readonly ComboBoxEdit _grade = Combo(TempCoefficients, 100);
    private readonly TextBlock _ratingLabel = Label("Power ≥");
    private readonly TextBlock _gradeLabel = Label("TCR");
    private readonly CheckEdit _inStock = new CheckEdit { Content = "In stock", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };
    private readonly CheckEdit _basicOnly = new CheckEdit { Content = "Basic parts only", Margin = new Thickness(0, 0, 12, 0) };
    private readonly GridControl _grid = new GridControl();
    private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly CheckEdit _closeDocs = new CheckEdit { Content = "Close libraries after adding", Margin = new Thickness(0, 0, 16, 0) };
    private readonly CheckEdit _place = new CheckEdit { Content = "Place in schematic" };
    private readonly SimpleButton _saveModel = Button("Save 3D model…", 110);
    private readonly SimpleButton _add = Button("Add to library", 120);
    private readonly SimpleButton _cancel = Button("Cancel", 80);
    private readonly SimpleButton _keywordSearch = Button("Search", 80);
    private readonly SimpleButton _parametricSearch = Button("Search", 80);
    private readonly Image _thumbnail = new Image { Height = 90, Stretch = Stretch.Uniform };
    private readonly Canvas _symbolCanvas = new Canvas { Width = 100, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas _footprintCanvas = new Canvas { Width = 100, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer _symbolView;
    private readonly ScrollViewer _footprintView;
    private readonly CanvasZoomPanHelper _symbolZoom;
    private readonly CanvasZoomPanHelper _footprintZoom;
    private EeFootprint3dModel _currentModel;

    /// <summary>The parts chosen for import, populated when the dialog closes with OK.</summary>
    public List<ComponentSelection> SelectedComponents { get; } = new List<ComponentSelection>();

    public bool CloseDocuments => _closeDocs.IsChecked == true;
    public bool PlaceInSchematic => _place.IsChecked == true;

    public LoaderWindow() {
      Title = $"{PluginInfo.DisplayName} — JLCPCB / LCSC parts";
      Width = 1180;
      Height = 660;
      MinWidth = 940;
      MinHeight = 520;
      WindowStartupLocation = WindowStartupLocation.CenterScreen;
      ShowInTaskbar = false;
      ResizeMode = ResizeMode.CanResize;

      _closeDocs.IsChecked = Settings.Current.CloseDocumentsAfterAdding;
      _place.IsChecked = Settings.Current.PlaceInSchematic;

      _symbolView = PreviewViewer(_symbolCanvas);
      _footprintView = PreviewViewer(_footprintCanvas);
      _symbolZoom = new CanvasZoomPanHelper(_symbolCanvas);
      _footprintZoom = new CanvasZoomPanHelper(_footprintCanvas);
      _symbolView.ScrollChanged += (s, e) => {
        if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) {
          _symbolZoom.FitToBoundingBox();
        }
      };
      _footprintView.ScrollChanged += (s, e) => {
        if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) {
          _footprintZoom.FitToBoundingBox();
        }
      };

      ConfigureGrid();
      Content = BuildLayout();
      WireEvents();
      Loaded += (s, e) => {
        ApplyAltiumTheme();
        _keywordBox.Focus();
      };
    }

    // ---------------------------------------------------------------------------------------------
    // Layout
    // ---------------------------------------------------------------------------------------------

    private UIElement BuildLayout() {
      var root = new Grid();
      root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

      var tabs = new DXTabControl { Margin = new Thickness(12, 12, 12, 8) };
      tabs.Items.Add(new DXTabItem { Header = "Part number / keyword", Content = BuildKeywordPanel() });
      tabs.Items.Add(new DXTabItem { Header = "Resistors & capacitors", Content = BuildParametricPanel() });
      Grid.SetRow(tabs, 0);
      root.Children.Add(tabs);

      _grid.Margin = new Thickness(12, 0, 12, 8);
      Grid.SetRow(_grid, 1);
      root.Children.Add(_grid);

      var bottom = new DockPanel { Margin = new Thickness(12, 0, 12, 12), LastChildFill = false };
      var options = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      options.Children.Add(_status);
      options.Children.Add(_closeDocs);
      options.Children.Add(_place);
      DockPanel.SetDock(options, Dock.Left);
      bottom.Children.Add(options);
      var buttons = new StackPanel { Orientation = Orientation.Horizontal };
      _saveModel.Margin = new Thickness(0, 0, 8, 0);
      _add.Margin = new Thickness(0, 0, 8, 0);
      buttons.Children.Add(_saveModel);
      buttons.Children.Add(_add);
      buttons.Children.Add(_cancel);
      DockPanel.SetDock(buttons, Dock.Right);
      bottom.Children.Add(buttons);
      Grid.SetRow(bottom, 2);
      root.Children.Add(bottom);

      var preview = new Grid { Margin = new Thickness(0, 12, 12, 12) };
      preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      var title = new TextBlock { Text = "Preview", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
      preview.Children.Add(title);
      Grid.SetRow(_thumbnail, 1);
      _thumbnail.Margin = new Thickness(0, 0, 0, 8);
      preview.Children.Add(_thumbnail);
      _symbolView.Margin = new Thickness(0, 0, 0, 8);
      Grid.SetRow(_symbolView, 2);
      preview.Children.Add(_symbolView);
      Grid.SetRow(_footprintView, 3);
      preview.Children.Add(_footprintView);

      var previewBorder = new Border {
        BorderThickness = new Thickness(1, 0, 0, 0),
        BorderBrush = SystemColors.ControlDarkBrush,
        Padding = new Thickness(10, 0, 0, 0),
        Child = preview,
      };
      Grid.SetColumn(previewBorder, 1);
      Grid.SetRowSpan(previewBorder, 3);
      root.Children.Add(previewBorder);
      return root;
    }

    private UIElement BuildKeywordPanel() {
      var panel = new DockPanel { Margin = new Thickness(8) };
      DockPanel.SetDock(_keywordSearch, Dock.Right);
      _keywordSearch.Margin = new Thickness(8, 0, 0, 0);
      panel.Children.Add(_keywordSearch);
      panel.Children.Add(_keywordBox);
      return panel;
    }

    private UIElement BuildParametricPanel() {
      var panel = new WrapPanel { Margin = new Thickness(8), Orientation = Orientation.Horizontal };
      void AddField(TextBlock label, FrameworkElement editor) {
        var field = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 14, 2) };
        field.Children.Add(label);
        field.Children.Add(editor);
        panel.Children.Add(field);
      }
      AddField(Label("Type"), _family);
      AddField(Label("Value"), _valueBox);
      AddField(Label("Package"), _package);
      AddField(Label("Tolerance"), _tolerance);
      AddField(_ratingLabel, _rating);
      AddField(_gradeLabel, _grade);
      var flags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
      flags.Children.Add(_inStock);
      flags.Children.Add(_basicOnly);
      panel.Children.Add(flags);
      panel.Children.Add(_parametricSearch);
      _family.SelectedIndex = 0;
      _package.SelectedItem = "0402";
      return panel;
    }

    private void ConfigureGrid() {
      _grid.AutoGenerateColumns = AutoGenerateColumnsMode.None;
      _grid.SelectionMode = MultiSelectMode.Row;
      _grid.ItemsSource = _rows;
      _grid.View = new TableView {
        ShowGroupPanel = false,
        ShowIndicator = false,
        AllowEditing = false,
        AutoWidth = false,
        AllowColumnMoving = false,
        NavigationStyle = GridViewNavigationStyle.Row,
        EditorShowMode = DevExpress.Xpf.Core.EditorShowMode.MouseDown,
      };

      GridColumn Column(string field, string header, double width, bool check = false) {
        var column = new GridColumn {
          FieldName = field,
          Header = header,
          Width = new GridColumnWidth(width),
          ReadOnly = true,
        };
        if (check) {
          column.EditSettings = new CheckEditSettings();
        }
        _grid.Columns.Add(column);
        return column;
      }
      Column(nameof(ResultRow.AddToLibrary), "Add", 42, check: true);
      Column(nameof(ResultRow.Lcsc), "LCSC", 80);
      Column(nameof(ResultRow.Mpn), "MPN", 150);
      Column(nameof(ResultRow.Value), "Value", 70);
      Column(nameof(ResultRow.Tolerance), "Tol.", 55);
      Column(nameof(ResultRow.Rating), "Volt./Power", 75);
      Column(nameof(ResultRow.Grade), "Diel./TCR", 85);
      Column(nameof(ResultRow.Package), "Package", 80);
      Column(nameof(ResultRow.Stock), "Stock", 80);
      Column(nameof(ResultRow.PartClass), "Class", 70);
      Column(nameof(ResultRow.Price), "Price", 65);
      Column(nameof(ResultRow.Manufacturer), "Manufacturer", 130);
      Column(nameof(ResultRow.HasFootprint), "FP", 34, check: true);
      Column(nameof(ResultRow.Has3d), "3D", 34, check: true);
      Column(nameof(ResultRow.Description), "Description", 320);
    }

    private void WireEvents() {
      _keywordSearch.Click += async (s, e) => await RunSearchAsync(KeywordSearchAsync);
      _parametricSearch.Click += async (s, e) => await RunSearchAsync(ParametricSearchAsync);
      _keywordBox.KeyDown += async (s, e) => {
        if (e.Key == Key.Enter) {
          e.Handled = true;
          await RunSearchAsync(KeywordSearchAsync);
        }
      };
      _valueBox.KeyDown += async (s, e) => {
        if (e.Key == Key.Enter) {
          e.Handled = true;
          await RunSearchAsync(ParametricSearchAsync);
        }
      };
      _family.EditValueChanged += (s, e) => UpdateFamilyFields();
      _grid.CurrentItemChanged += async (s, e) => await ShowPreviewAsync(e.NewItem as ResultRow);
      if (_grid.View is TableView view) {
        // Rows navigate as a whole, so the Add check box is toggled here rather than by an
        // in-place editor: a single click on the box, or a double click anywhere on the row.
        view.PreviewMouseLeftButtonUp += (s, e) => {
          var hit = view.CalcHitInfo(e.OriginalSource as DependencyObject);
          if (hit.InRowCell && hit.Column?.FieldName == nameof(ResultRow.AddToLibrary) &&
              _grid.GetRow(hit.RowHandle) is ResultRow row) {
            row.AddToLibrary = !row.AddToLibrary;
            e.Handled = true;
          }
        };
        view.RowDoubleClick += (s, e) => {
          if (e.HitInfo.Column?.FieldName != nameof(ResultRow.AddToLibrary) &&
              _grid.GetRow(e.HitInfo.RowHandle) is ResultRow row) {
            row.AddToLibrary = !row.AddToLibrary;
          }
        };
      }
      _add.Click += async (s, e) => await AddSelectedAsync();
      _cancel.Click += (s, e) => {
        DialogResult = false;
        Close();
      };
      _saveModel.Click += async (s, e) => await SaveModelAsync();
      UpdateButtons();
    }

    private void UpdateFamilyFields() {
      bool resistors = _family.SelectedIndex == 0;
      _ratingLabel.Text = resistors ? "Power ≥" : "Voltage ≥";
      _gradeLabel.Text = resistors ? "TCR" : "Dielectric";
      _rating.ItemsSource = resistors ? Powers : Voltages;
      _grade.ItemsSource = resistors ? TempCoefficients : Dielectrics;
      _rating.SelectedIndex = 0;
      _grade.SelectedIndex = 0;
    }

    private void UpdateButtons() {
      int count = _rows.Count(r => r.AddToLibrary);
      _add.IsEnabled = count > 0;
      _add.Content = count > 1 ? $"Add {count} to library" : "Add to library";
      _saveModel.IsEnabled = _currentModel != null;
    }

    // ---------------------------------------------------------------------------------------------
    // Searching
    // ---------------------------------------------------------------------------------------------

    private async Task RunSearchAsync(Func<CancellationToken, Task<List<ResultRow>>> search) {
      _keywordSearch.IsEnabled = _parametricSearch.IsEnabled = false;
      _status.Text = "Searching…";
      Mouse.OverrideCursor = Cursors.Wait;
      try {
        var rows = await search(_lifetime.Token);
        if (rows == null) {
          _status.Text = "";
          return;
        }
        // Parts already ticked stay at the top, so a list can be built up over several searches.
        var kept = _rows.Where(r => r.AddToLibrary).ToList();
        var keptCodes = new HashSet<string>(kept.Select(r => r.Lcsc), StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        foreach (var row in kept.Concat(rows.Where(r => !keptCodes.Contains(r.Lcsc)))) {
          row.CheckedChanged = _ => UpdateButtons();
          _rows.Add(row);
        }
        string found = rows.Count == 0 ? "No parts found" : $"{rows.Count} part{(rows.Count == 1 ? "" : "s")}";
        _status.Text = kept.Count > 0 ? $"{found} · {kept.Count} ticked" : found;
        // A single result, or an exact LCSC/MPN match, is ticked automatically.
        string typed = _keywordBox.Text?.Trim() ?? "";
        var exact = rows.Count == 1 ? rows[0] : rows.FirstOrDefault(
            r => string.Equals(r.Lcsc, typed, StringComparison.OrdinalIgnoreCase));
        if (exact != null && search == KeywordSearchAsync) {
          exact.AddToLibrary = true;
        } else if (rows.Count == 1) {
          rows[0].AddToLibrary = true;
        }
      } catch (OperationCanceledException) {
        _status.Text = "";
      } catch (Exception ex) {
        _status.Text = "Search failed";
        MessageBox.Show(this, $"Search failed: {ex.Message}", PluginInfo.DisplayName,
                        MessageBoxButton.OK, MessageBoxImage.Error);
      } finally {
        Mouse.OverrideCursor = null;
        _keywordSearch.IsEnabled = _parametricSearch.IsEnabled = true;
        UpdateButtons();
      }
    }

    private async Task<List<ResultRow>> KeywordSearchAsync(CancellationToken token) {
      string keyword = _keywordBox.Text?.Trim();
      if (string.IsNullOrEmpty(keyword)) {
        MessageBox.Show(this, "Enter an LCSC part number (e.g. C2040), a manufacturer part number or a keyword.",
                        PluginInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Information);
        return null;
      }
      var results = await Task.Run(() => _easyeda.SearchProductInfoAsync(keyword, token), token);
      bool Exact(EasyedaApi.PartInfo p) =>
          string.Equals(p.Part, keyword, StringComparison.OrdinalIgnoreCase) ||
          string.Equals(p.Name, keyword, StringComparison.OrdinalIgnoreCase);
      return results
          .OrderByDescending(Exact)
          .ThenByDescending(p => p.Facts?.PartClass?.StartsWith("Basic", StringComparison.OrdinalIgnoreCase) == true)
          .ThenByDescending(p => p.Stock)
          .Select(ResultRow.FromEasyeda)
          .ToList();
    }

    private async Task<List<ResultRow>> ParametricSearchAsync(CancellationToken token) {
      var query = new PassiveQuery {
        Family = _family.SelectedIndex == 0 ? PassiveFamily.Resistor : PassiveFamily.Capacitor,
        Package = Selected(_package),
        Tolerance = Selected(_tolerance),
        InStockOnly = _inStock.IsChecked == true,
        BasicOnly = _basicOnly.IsChecked == true,
      };
      string valueText = _valueBox.Text?.Trim();
      if (!string.IsNullOrEmpty(valueText)) {
        query.Value = EngValue.Parse(valueText);
        if (!query.Value.HasValue) {
          MessageBox.Show(this, $"\"{valueText}\" is not a value. Try 10k, 4k7, 100R, 100nF, 0.1u or 4u7.",
                          PluginInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Information);
          return null;
        }
        if (query.Family == PassiveFamily.Capacitor && query.Value.Value >= 1e-3 &&
            !valueText.Contains("F", StringComparison.OrdinalIgnoreCase)) {
          // "100n" style input is fine; a bare "100" for a capacitor almost always means pF.
          query.Value = query.Value.Value * 1e-12;
        }
      }
      if (query.Family == PassiveFamily.Capacitor) {
        query.MinVoltage = EngValue.ParseQuantity(Selected(_rating));
        query.Dielectric = Selected(_grade);
      } else {
        query.MinPower = EngValue.ParseQuantity(Selected(_rating));
        query.TempCoefficient = Selected(_grade);
      }
      var results = await Task.Run(() => _jlcpcb.SearchAsync(query, MaxParametricResults, token), token);
      return results.Select(ResultRow.FromJlcpcb).ToList();
    }

    private static string Selected(ComboBoxEdit combo) {
      string text = combo.EditValue?.ToString();
      return string.IsNullOrEmpty(text) || text == "Any" ? null : text;
    }

    // ---------------------------------------------------------------------------------------------
    // Preview
    // ---------------------------------------------------------------------------------------------

    private async Task ShowPreviewAsync(ResultRow row) {
      _previewCts.Cancel();
      _previewCts.Dispose();
      _previewCts = new CancellationTokenSource();
      var token = _previewCts.Token;

      _thumbnail.Source = null;
      _symbolCanvas.Children.Clear();
      _footprintCanvas.Children.Clear();
      _currentModel = null;
      UpdateButtons();
      if (row == null) {
        return;
      }

      try {
        row.Component ??= await Task.Run(() => _easyeda.GetComponentJsonAsync(row.Lcsc, token), token);
        if (token.IsCancellationRequested || row.Component?.Component == null) {
          return;
        }
        var component = row.Component.Component;
        row.HasFootprint = component.PackageDetail?.Footprint != null;
        row.Has3d = component.PackageDetail?.Footprint?.GetModel() != null;

        if (component.Symbol?.Shapes != null) {
          SymbolDrawing.DrawComponent(_symbolCanvas, component.Symbol.Shapes);
          _ = Dispatcher.InvokeAsync(_symbolZoom.FitToBoundingBox, DispatcherPriority.Loaded);
        }
        var footprint = component.PackageDetail?.Footprint;
        if (footprint != null) {
          _currentModel = footprint.GetModel();
          footprint.DrawToCanvas(_footprintCanvas, new EeFootprintContext {
            Box = footprint.BoundingBox,
            Layers = footprint.Layers,
            CancelToken = token,
          });
          _ = Dispatcher.InvokeAsync(_footprintZoom.FitToBoundingBox, DispatcherPriority.Loaded);
        }
        UpdateButtons();

        if (!string.IsNullOrEmpty(component.Thumb)) {
          var image = await Task.Run(() => _easyeda.LoadPngAsync(component.Thumb, token), token);
          if (!token.IsCancellationRequested) {
            _thumbnail.Source = image;
          }
        }
      } catch (OperationCanceledException) {
      } catch (Exception ex) {
        Log.Debug($"Preview failed for {row.Lcsc}: {ex.Message}");
      }
    }

    // ---------------------------------------------------------------------------------------------
    // Adding
    // ---------------------------------------------------------------------------------------------

    private async Task AddSelectedAsync() {
      var chosen = _rows.Where(r => r.AddToLibrary).ToList();
      if (chosen.Count == 0) {
        return;
      }
      _add.IsEnabled = _cancel.IsEnabled = false;
      _status.Text = "Downloading part data…";
      Mouse.OverrideCursor = Cursors.Wait;
      var token = _lifetime.Token;
      try {
        // Fetch everything in parallel: the EasyEDA part facts and the symbol/footprint JSON.
        await Task.WhenAll(chosen.Select(row => Task.Run(async () => {
          var infoTask = row.PartInfo == null ? _easyeda.GetPartAsync(row.Lcsc, token) : Task.FromResult(row.PartInfo);
          var jsonTask = row.Component == null ? _easyeda.GetComponentJsonAsync(row.Lcsc, token) : Task.FromResult(row.Component);
          await Task.WhenAll(infoTask, jsonTask).ConfigureAwait(false);
          row.PartInfo = infoTask.Result;
          row.Component = jsonTask.Result;
        }, token)));

        SelectedComponents.Clear();
        var missing = new List<string>();
        foreach (var row in chosen) {
          var component = row.Component?.Component;
          if (component == null || row.PartInfo == null) {
            missing.Add(row.Lcsc);
            continue;
          }
          var footprint = component.PackageDetail?.Footprint;
          SelectedComponents.Add(new ComponentSelection {
            PartInfo = row.PartInfo,
            Root = row.Component,
            IncludeFootprint = footprint != null,
            Include3dModel = footprint?.GetModel() != null,
          });
        }
        if (missing.Count > 0) {
          MessageBox.Show(this, $"No EasyEDA symbol/footprint is available for: {string.Join(", ", missing)}",
                          PluginInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (SelectedComponents.Count == 0) {
          return;
        }

        Settings.Current.CloseDocumentsAfterAdding = CloseDocuments;
        Settings.Current.PlaceInSchematic = PlaceInSchematic;
        Settings.Current.Save();
        DialogResult = true;
        Close();
      } catch (OperationCanceledException) {
      } catch (Exception ex) {
        MessageBox.Show(this, $"Failed to download part data: {ex.Message}", PluginInfo.DisplayName,
                        MessageBoxButton.OK, MessageBoxImage.Error);
      } finally {
        Mouse.OverrideCursor = null;
        _cancel.IsEnabled = true;
        _status.Text = "";
        UpdateButtons();
      }
    }

    private async Task SaveModelAsync() {
      var model = _currentModel;
      if (model == null) {
        return;
      }
      var dialog = new SaveFileDialog {
        Title = "Save 3D model",
        Filter = "STEP files (*.step)|*.step|All files (*.*)|*.*",
        FileName = $"{model.Name}.step",
        DefaultExt = "step",
      };
      if (dialog.ShowDialog(this) != true) {
        return;
      }
      try {
        byte[] data = await Task.Run(() => _easyeda.LoadModelAsync(model.Uuid, _lifetime.Token));
        await File.WriteAllBytesAsync(dialog.FileName, data);
        _status.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
      } catch (Exception ex) {
        MessageBox.Show(this, $"Failed to save model: {ex.Message}", PluginInfo.DisplayName,
                        MessageBoxButton.OK, MessageBoxImage.Error);
      }
    }

    protected override void OnClosing(CancelEventArgs e) {
      _lifetime.Cancel();
      _previewCts.Cancel();
      base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e) {
      _lifetime.Dispose();
      _previewCts.Dispose();
      base.OnClosed(e);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static ComboBoxEdit Combo(IEnumerable<string> items, double width) {
      var combo = new ComboBoxEdit { Width = width, Height = 24, IsTextEditable = false, ItemsSource = items.ToList() };
      combo.SelectedIndex = 0;
      return combo;
    }

    private static TextBlock Label(string text) =>
        new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    private static SimpleButton Button(string text, double width) =>
        new SimpleButton { Content = text, Width = width, Height = 24 };

    private static ScrollViewer PreviewViewer(Canvas canvas) => new ScrollViewer {
      Background = Brushes.Black,
      HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
      VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
      Content = canvas,
    };

    /// <summary>Matches the window background and text colour to Altium's current skin.</summary>
    private void ApplyAltiumTheme() {
      Brush background;
      Brush foreground;
      try {
        var skin = DevExpress.Skins.CommonSkins.GetSkin(new DevExpress.LookAndFeel.UserLookAndFeel(this));
        var window = skin.Colors.GetColor("Window");
        var text = skin.Colors.GetColor("WindowText");
        background = new SolidColorBrush(Color.FromArgb(window.A, window.R, window.G, window.B));
        foreground = new SolidColorBrush(Color.FromArgb(text.A, text.R, text.G, text.B));
      } catch (Exception ex) {
        Log.Debug($"Theme detection failed, using dark defaults: {ex.Message}");
        background = new SolidColorBrush(Color.FromRgb(45, 45, 48));
        foreground = new SolidColorBrush(Color.FromRgb(241, 241, 241));
      }
      if (Content is Panel panel) {
        panel.Background = background;
      }
      Resources[SystemColors.WindowTextBrushKey] = foreground;
      ApplyForeground(this, foreground);
    }

    private static void ApplyForeground(DependencyObject parent, Brush brush) {
      int count = VisualTreeHelper.GetChildrenCount(parent);
      for (int i = 0; i < count; ++i) {
        var child = VisualTreeHelper.GetChild(parent, i);
        if (child is TextBlock text) {
          text.Foreground = brush;
        } else if (child is ContentControl content && child is not GridControl) {
          content.Foreground = brush;
        }
        ApplyForeground(child, brush);
      }
    }
  }
}
