using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
  /// SDK. Every tab searches the live JLCPCB parts library and fills one shared results grid:
  ///  * General Search: part number, MPN or keyword (EasyEDA search as a fallback).
  ///  * Resistors, Capacitors, Inductors &amp; Ferrite Beads: filters like jlcpcb.com/parts.
  ///  * Browse Categories: the JLCPCB category tree, then refine within a category.
  /// Ticked parts stay in the list across searches so a whole BOM can be collected at once.
  /// </summary>
  public sealed class LoaderWindow : Window {
    private static readonly string[] ResistorTolerances = { "Any", "±0.1%", "±0.5%", "±1%", "±2%", "±5%" };
    private static readonly string[] CapacitorTolerances = { "Any", "±0.25pF", "±0.5pF", "±1%", "±2%", "±5%", "±10%", "±20%" };
    private static readonly string[] InductorTolerances = { "Any", "±2%", "±3%", "±5%", "±10%", "±20%", "±25%", "±30%" };
    private static readonly string[] Powers = { "Any", "31.25mW", "50mW", "62.5mW", "100mW", "125mW", "250mW", "500mW", "1W" };
    private static readonly string[] TempCoefficients = { "Any", "±25ppm/℃", "±50ppm/℃", "±100ppm/℃", "±200ppm/℃" };
    private static readonly string[] Voltages = { "Any", "4V", "6.3V", "10V", "16V", "25V", "35V", "50V", "63V", "100V", "250V", "500V", "1kV" };
    private static readonly string[] Dielectrics = { "Any", "C0G", "X5R", "X7R", "X6S", "X7S", "X8R", "Y5V" };
    private static readonly string[] Currents = { "Any", "100mA", "200mA", "300mA", "500mA", "1A", "2A", "3A", "5A", "10A" };
    private static readonly string[] SortLabels = { "Basic parts first", "Stock: high to low", "Price: low to high", "Price: high to low" };

    private const int MaxPassiveResults = 200;
    private const int PageSize = 100;

    private readonly EasyedaApi _easyeda = new EasyedaApi();
    private readonly JlcpcbApi _jlcpcb = new JlcpcbApi();
    private readonly ObservableCollection<ResultRow> _rows = new ObservableCollection<ResultRow>();
    private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
    private CancellationTokenSource _previewCts = new CancellationTokenSource();

    // Shared search options
    private readonly CheckEdit _inStock = new CheckEdit { Content = "In stock", IsChecked = true, Margin = new Thickness(0, 0, 14, 0) };
    private readonly CheckEdit _basicOnly = new CheckEdit { Content = "Basic parts only", Margin = new Thickness(0, 0, 18, 0) };
    private readonly ComboBoxEdit _sort = Combo(SortLabels, 150);

    // General search
    private readonly TextEdit _keywordBox = new TextEdit { Height = 24, NullText = "LCSC number (C2040), several LCSC numbers (C2040, C25744), manufacturer part number or keyword" };

    // Resistors
    private readonly TextEdit _resValue = ValueBox("10k");
    private readonly ComboBoxEdit _resPackage = PackageCombo(PassiveType.Of(PassiveFamily.Resistor)[0]);
    private readonly ComboBoxEdit _resTolerance = Combo(ResistorTolerances, 80);
    private readonly ComboBoxEdit _resPower = Combo(Powers, 90);
    private readonly ComboBoxEdit _resTcr = Combo(TempCoefficients, 105);

    // Capacitors
    private readonly ComboBoxEdit _capType = TypeCombo(PassiveFamily.Capacitor);
    private readonly TextEdit _capValue = ValueBox("100nF");
    private readonly ComboBoxEdit _capPackage = PackageCombo(PassiveType.Of(PassiveFamily.Capacitor)[0]);
    private readonly ComboBoxEdit _capTolerance = Combo(CapacitorTolerances, 80);
    private readonly ComboBoxEdit _capVoltage = Combo(Voltages, 75);
    private readonly ComboBoxEdit _capDielectric = Combo(Dielectrics, 75);

    // Inductors and ferrite beads
    private readonly ComboBoxEdit _indType = TypeCombo(PassiveFamily.Inductor, PassiveFamily.FerriteBead);
    private readonly TextEdit _indValue = ValueBox("10uH");
    private readonly TextBlock _indValueLabel = Label("Inductance");
    private readonly ComboBoxEdit _indPackage = PackageCombo(PassiveType.Of(PassiveFamily.Inductor)[0]);
    private readonly ComboBoxEdit _indTolerance = Combo(InductorTolerances, 80);
    private readonly ComboBoxEdit _indCurrent = Combo(Currents, 80);

    // Category browser
    private readonly TextEdit _categoryFilter = new TextEdit { Height = 24, Width = 240, NullText = "Find a category (e.g. mosfet, ldo, usb)" };
    private readonly ListBoxEdit _groupList = new ListBoxEdit { Width = 240, Height = 190, DisplayMember = nameof(JlcCategory.Label) };
    private readonly WrapPanel _subcategoryPanel = new WrapPanel { Orientation = Orientation.Horizontal };
    private readonly TextBlock _subcategoryHint = new TextBlock { Margin = new Thickness(4), Opacity = 0.7 };
    private readonly Grid _picker = new Grid { Height = 190, Margin = new Thickness(0, 6, 0, 6) };
    private readonly TextBlock _breadcrumb = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 12, 0) };
    private readonly SimpleButton _changeCategory = Button("Change category", 115);
    private readonly TextEdit _browseKeyword = new TextEdit { Height = 24, Width = 220, NullText = "Refine (e.g. 30V SOT-23 N-channel)" };
    private readonly ComboBoxEdit _browsePackage = new ComboBoxEdit { Width = 120, Height = 24, IsTextEditable = true, NullText = "Any package" };
    private JlcCategory _browseCategory;
    private bool _categoriesRequested;

    // Results and actions
    private readonly GridControl _grid = new GridControl();
    private GridColumn _valueColumn;
    private GridColumn _toleranceColumn;
    private GridColumn _ratingColumn;
    private GridColumn _gradeColumn;
    private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly SimpleButton _loadMore = Button("Load more", 85);
    private readonly CheckEdit _closeDocs = new CheckEdit { Content = "Close libraries after adding", Margin = new Thickness(0, 0, 16, 0) };
    private readonly CheckEdit _place = new CheckEdit { Content = "Place in schematic" };
    private readonly SimpleButton _saveModel = Button("Save 3D model…", 110);
    private readonly SimpleButton _add = Button("Add to library", 120);
    private readonly SimpleButton _cancel = Button("Cancel", 80);
    private readonly List<SimpleButton> _searchButtons = new List<SimpleButton>();
    private readonly Image _thumbnail = new Image { Height = 90, Stretch = Stretch.Uniform };
    private readonly Canvas _symbolCanvas = new Canvas { Width = 100, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas _footprintCanvas = new Canvas { Width = 100, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollViewer _symbolView;
    private readonly ScrollViewer _footprintView;
    private readonly CanvasZoomPanHelper _symbolZoom;
    private readonly CanvasZoomPanHelper _footprintZoom;
    private EeFootprint3dModel _currentModel;

    // The last search, re-run when the sort order or stock/Basic filters change.
    private Func<CancellationToken, Task<SearchOutcome>> _lastSearch;

    // Paging for general and category searches ("Load more").
    private JlcSearch _pagedSearch;
    private int _pagedTotal;
    private DateTime _fetchedAt;

    /// <summary>What a search returned, and how to describe it.</summary>
    private sealed class SearchOutcome {
      public List<ResultRow> Rows { get; set; } = new List<ResultRow>();
      public int Total { get; set; }
      public JlcSearch Paged { get; set; }
      public PassiveFamily? Family { get; set; }
      public bool Live { get; set; } = true;
      public string ExactCode { get; set; }
      /// <summary>A list of LCSC numbers was searched: these rows are all ticked.</summary>
      public bool TickAll { get; set; }
      public string Note { get; set; }
    }

    /// <summary>The parts chosen for import, populated when the dialog closes with OK.</summary>
    public List<ComponentSelection> SelectedComponents { get; } = new List<ComponentSelection>();

    public bool CloseDocuments => _closeDocs.IsChecked == true;
    public bool PlaceInSchematic => _place.IsChecked == true;

    public LoaderWindow() {
      Title = $"{PluginInfo.DisplayName} — JLCPCB / LCSC parts";
      Width = 1220;
      Height = 720;
      MinWidth = 980;
      MinHeight = 560;
      WindowStartupLocation = WindowStartupLocation.CenterScreen;
      ShowInTaskbar = false;
      ResizeMode = ResizeMode.CanResize;

      if (Settings.Current.WindowMaximized) {
        WindowState = WindowState.Maximized;
      }
      _closeDocs.IsChecked = Settings.Current.CloseDocumentsAfterAdding;
      _place.IsChecked = Settings.Current.PlaceInSchematic;
      _sort.SelectedIndex = 0;
      _loadMore.Visibility = Visibility.Collapsed;
      _changeCategory.Visibility = Visibility.Collapsed;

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
      root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

      var tabs = new DXTabControl { Margin = new Thickness(12, 12, 12, 6) };
      tabs.Items.Add(new DXTabItem { Header = "General Search (Part Number/Keyword)", Content = BuildGeneralPanel() });
      tabs.Items.Add(new DXTabItem { Header = "Resistors", Content = BuildResistorPanel() });
      tabs.Items.Add(new DXTabItem { Header = "Capacitors", Content = BuildCapacitorPanel() });
      tabs.Items.Add(new DXTabItem { Header = "Inductors & Ferrite Beads", Content = BuildInductorPanel() });
      var browseTab = new DXTabItem { Header = "Browse Categories", Content = BuildBrowsePanel() };
      tabs.Items.Add(browseTab);
      tabs.SelectionChanged += async (s, e) => {
        if (tabs.SelectedItem == browseTab) {
          await LoadCategoriesAsync();
        }
      };
      Grid.SetRow(tabs, 0);
      root.Children.Add(tabs);

      var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 12, 6) };
      options.Children.Add(_inStock);
      options.Children.Add(_basicOnly);
      options.Children.Add(Label("Sort by"));
      options.Children.Add(_sort);
      options.Children.Add(new TextBlock {
        Text = "Stock and prices are live from JLCPCB",
        Opacity = 0.6,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(18, 0, 0, 0),
      });
      Grid.SetRow(options, 1);
      root.Children.Add(options);

      _grid.Margin = new Thickness(12, 0, 12, 8);
      Grid.SetRow(_grid, 2);
      root.Children.Add(_grid);

      var bottom = new DockPanel { Margin = new Thickness(12, 0, 12, 12), LastChildFill = false };
      var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
      left.Children.Add(_status);
      _loadMore.Margin = new Thickness(0, 0, 16, 0);
      left.Children.Add(_loadMore);
      left.Children.Add(_closeDocs);
      left.Children.Add(_place);
      DockPanel.SetDock(left, Dock.Left);
      bottom.Children.Add(left);
      var buttons = new StackPanel { Orientation = Orientation.Horizontal };
      _saveModel.Margin = new Thickness(0, 0, 8, 0);
      _add.Margin = new Thickness(0, 0, 8, 0);
      buttons.Children.Add(_saveModel);
      buttons.Children.Add(_add);
      buttons.Children.Add(_cancel);
      DockPanel.SetDock(buttons, Dock.Right);
      bottom.Children.Add(buttons);
      Grid.SetRow(bottom, 3);
      root.Children.Add(bottom);

      var preview = new Grid { Margin = new Thickness(0, 12, 12, 12) };
      preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      preview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
      preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
      preview.Children.Add(new TextBlock { Text = "Preview", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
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
      Grid.SetRowSpan(previewBorder, 4);
      root.Children.Add(previewBorder);
      return root;
    }

    private UIElement BuildGeneralPanel() {
      var panel = new DockPanel { Margin = new Thickness(8) };
      var search = SearchButton(GeneralSearchAsync);
      DockPanel.SetDock(search, Dock.Right);
      search.Margin = new Thickness(8, 0, 0, 0);
      panel.Children.Add(search);
      panel.Children.Add(_keywordBox);
      OnEnter(_keywordBox, GeneralSearchAsync);
      return panel;
    }

    private UIElement BuildResistorPanel() => FilterRow(ResistorSearchAsync,
        (Label("Resistance"), _resValue), (Label("Package"), _resPackage), (Label("Tolerance"), _resTolerance),
        (Label("Power ≥"), _resPower), (Label("TCR"), _resTcr));

    private UIElement BuildCapacitorPanel() => FilterRow(CapacitorSearchAsync,
        (Label("Type"), _capType), (Label("Capacitance"), _capValue), (Label("Package"), _capPackage),
        (Label("Tolerance"), _capTolerance), (Label("Voltage ≥"), _capVoltage), (Label("Dielectric"), _capDielectric));

    private UIElement BuildInductorPanel() => FilterRow(InductorSearchAsync,
        (Label("Type"), _indType), (_indValueLabel, _indValue), (Label("Package"), _indPackage),
        (Label("Tolerance"), _indTolerance), (Label("Current ≥"), _indCurrent));

    private UIElement FilterRow(Func<CancellationToken, Task<SearchOutcome>> search,
                                params (TextBlock label, FrameworkElement editor)[] fields) {
      var panel = new WrapPanel { Margin = new Thickness(8), Orientation = Orientation.Horizontal };
      foreach (var (label, editor) in fields) {
        var field = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 14, 2) };
        field.Children.Add(label);
        field.Children.Add(editor);
        panel.Children.Add(field);
        if (editor is TextEdit text && editor is not ComboBoxEdit) {
          OnEnter(text, search);
        }
      }
      panel.Children.Add(SearchButton(search));
      return panel;
    }

    private UIElement BuildBrowsePanel() {
      var panel = new StackPanel { Margin = new Thickness(8) };

      var top = new DockPanel { LastChildFill = false };
      top.Children.Add(_categoryFilter);
      top.Children.Add(_breadcrumb);
      top.Children.Add(_changeCategory);
      panel.Children.Add(top);

      _picker.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      _picker.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      _picker.Children.Add(_groupList);
      var subcategories = new StackPanel();
      subcategories.Children.Add(_subcategoryHint);
      subcategories.Children.Add(_subcategoryPanel);
      var scroll = new ScrollViewer {
        Content = subcategories,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(10, 0, 0, 0),
      };
      Grid.SetColumn(scroll, 1);
      _picker.Children.Add(scroll);
      panel.Children.Add(_picker);

      var refine = new StackPanel { Orientation = Orientation.Horizontal };
      refine.Children.Add(Label("Keyword"));
      refine.Children.Add(_browseKeyword);
      refine.Children.Add(new Border { Width = 14 });
      refine.Children.Add(Label("Package"));
      refine.Children.Add(_browsePackage);
      refine.Children.Add(new Border { Width = 14 });
      refine.Children.Add(SearchButton(BrowseSearchAsync));
      OnEnter(_browseKeyword, BrowseSearchAsync);
      panel.Children.Add(refine);
      _subcategoryHint.Text = "Loading the JLCPCB categories…";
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
        AllowSorting = true,
        AutoWidth = false,
        AllowColumnMoving = false,
        NavigationStyle = GridViewNavigationStyle.Row,
        EditorShowMode = DevExpress.Xpf.Core.EditorShowMode.MouseDown,
      };

      GridColumn Column(string field, string header, double width, BaseEditSettings settings = null) {
        var column = new GridColumn {
          FieldName = field,
          Header = header,
          Width = new GridColumnWidth(width),
          ReadOnly = true,
          EditSettings = settings,
        };
        _grid.Columns.Add(column);
        return column;
      }
      Column(nameof(ResultRow.AddToLibrary), "Add", 42, new CheckEditSettings());
      Column(nameof(ResultRow.Lcsc), "LCSC", 80);
      Column(nameof(ResultRow.Mpn), "MPN", 150);
      _valueColumn = Column(nameof(ResultRow.Value), "Value", 75);
      _toleranceColumn = Column(nameof(ResultRow.Tolerance), "Tol.", 55);
      _ratingColumn = Column(nameof(ResultRow.Rating), "Rating", 75);
      _gradeColumn = Column(nameof(ResultRow.Grade), "Grade", 90);
      Column(nameof(ResultRow.Package), "Package", 90);
      Column(nameof(ResultRow.Stock), "Stock", 80, new TextEditSettings { DisplayFormat = "N0", HorizontalContentAlignment = EditSettingsHorizontalAlignment.Right });
      Column(nameof(ResultRow.UnitPrice), "Price", 70, new TextEditSettings { DisplayFormat = "$0.0000", HorizontalContentAlignment = EditSettingsHorizontalAlignment.Right });
      Column(nameof(ResultRow.PartClass), "Class", 70);
      Column(nameof(ResultRow.Manufacturer), "Manufacturer", 130);
      Column(nameof(ResultRow.Category), "Category", 150);
      Column(nameof(ResultRow.HasFootprint), "FP", 34, new CheckEditSettings());
      Column(nameof(ResultRow.Has3d), "3D", 34, new CheckEditSettings());
      Column(nameof(ResultRow.Description), "Description", 360);
    }

    private void WireEvents() {
      _sort.EditValueChanged += async (s, e) => await RerunAsync();
      _inStock.EditValueChanged += async (s, e) => await RerunAsync();
      _basicOnly.EditValueChanged += async (s, e) => await RerunAsync();
      _loadMore.Click += async (s, e) => await LoadMoreAsync();
      _capType.EditValueChanged += (s, e) => {
        var type = (PassiveType)_capType.SelectedItem;
        SetPackages(_capPackage, type);
        _capDielectric.IsEnabled = type.HasDielectric;
        if (!type.HasDielectric) {
          _capDielectric.SelectedIndex = 0;
        }
      };
      _indType.EditValueChanged += (s, e) => {
        var type = (PassiveType)_indType.SelectedItem;
        SetPackages(_indPackage, type);
        bool bead = type.Family == PassiveFamily.FerriteBead;
        _indValueLabel.Text = bead ? "Impedance @100MHz" : "Inductance";
        _indValue.NullText = bead ? "600R" : "10uH";
      };
      _groupList.EditValueChanged += (s, e) => ShowSubcategories();
      _categoryFilter.EditValueChanged += (s, e) => FilterCategories();
      _changeCategory.Click += (s, e) => ShowPicker(true);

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

    private void UpdateButtons() {
      int count = _rows.Count(r => r.AddToLibrary);
      _add.IsEnabled = count > 0;
      _add.Content = count > 1 ? $"Add {count} to library" : "Add to library";
      _saveModel.IsEnabled = _currentModel != null;
    }

    // ---------------------------------------------------------------------------------------------
    // Running searches
    // ---------------------------------------------------------------------------------------------

    private JlcSort SortOrder => (JlcSort)Math.Max(0, _sort.SelectedIndex);
    private bool InStockOnly => _inStock.IsChecked == true;
    private bool BasicOnly => _basicOnly.IsChecked == true;

    private Task RerunAsync() => _lastSearch != null ? RunSearchAsync(_lastSearch) : Task.CompletedTask;

    private async Task RunSearchAsync(Func<CancellationToken, Task<SearchOutcome>> search) {
      SetSearching(true);
      try {
        var outcome = await search(_lifetime.Token);
        if (outcome == null) {
          return;
        }
        _lastSearch = search;
        _pagedSearch = outcome.Paged;
        _pagedTotal = outcome.Total;
        _fetchedAt = DateTime.Now;

        // Parts already ticked stay at the top, so a list can be built up over several searches.
        var kept = _rows.Where(r => r.AddToLibrary).ToList();
        var keptCodes = new HashSet<string>(kept.Select(r => r.Lcsc), StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        foreach (var row in kept.Concat(outcome.Rows.Where(r => !keptCodes.Contains(r.Lcsc)))) {
          row.CheckedChanged = _ => {
            UpdateButtons();
            UpdateStatus();
          };
          _rows.Add(row);
        }
        // An exact LCSC number match is ticked automatically.
        var exact = outcome.ExactCode == null ? null : outcome.Rows.FirstOrDefault(
            r => string.Equals(r.Lcsc, outcome.ExactCode, StringComparison.OrdinalIgnoreCase));
        if (exact != null) {
          exact.AddToLibrary = true;
        }
        if (outcome.TickAll) {
          foreach (var row in outcome.Rows) {
            row.AddToLibrary = true;
          }
        }
        _grid.View.ScrollIntoView(0);
        ConfigureSpecColumns(outcome.Family);
        UpdateStatus(outcome.Live);
        if (outcome.Note != null) {
          Info(outcome.Note);
        }
      } catch (OperationCanceledException) {
        _status.Text = "";
      } catch (Exception ex) {
        _status.Text = "Search failed";
        MessageBox.Show(this, $"Search failed: {ex.Message}", PluginInfo.DisplayName,
                        MessageBoxButton.OK, MessageBoxImage.Error);
      } finally {
        SetSearching(false);
      }
    }

    private async Task LoadMoreAsync() {
      if (_pagedSearch == null) {
        return;
      }
      SetSearching(true);
      try {
        _pagedSearch.Page++;
        var page = await Task.Run(() => _jlcpcb.SearchAsync(_pagedSearch, _lifetime.Token), _lifetime.Token);
        var have = new HashSet<string>(_rows.Select(r => r.Lcsc), StringComparer.OrdinalIgnoreCase);
        foreach (var part in JlcpcbApi.Order(page.Parts, _pagedSearch.Sort).Where(p => !have.Contains(p.LcscCode))) {
          var row = ResultRow.FromJlcpcb(part);
          row.CheckedChanged = _ => {
            UpdateButtons();
            UpdateStatus();
          };
          _rows.Add(row);
        }
        ConfigureSpecColumns(null);
        UpdateStatus();
      } catch (OperationCanceledException) {
      } catch (Exception ex) {
        MessageBox.Show(this, $"Loading more parts failed: {ex.Message}", PluginInfo.DisplayName,
                        MessageBoxButton.OK, MessageBoxImage.Error);
      } finally {
        SetSearching(false);
      }
    }

    private void SetSearching(bool busy) {
      foreach (var button in _searchButtons) {
        button.IsEnabled = !busy;
      }
      _loadMore.IsEnabled = !busy;
      Mouse.OverrideCursor = busy ? Cursors.Wait : null;
      if (busy) {
        _status.Text = "Searching JLCPCB…";
      } else {
        UpdateButtons();
      }
    }

    private void UpdateStatus(bool live = true) {
      int ticked = _rows.Count(r => r.AddToLibrary);
      string count = _pagedSearch != null && _pagedTotal > _rows.Count
          ? $"{_rows.Count:N0} of {_pagedTotal:N0} parts"
          : $"{_rows.Count:N0} part{(_rows.Count == 1 ? "" : "s")}";
      string when = live ? $" · live {_fetchedAt:HH:mm}" : " · EasyEDA results";
      _status.Text = (_rows.Count == 0 ? "No parts found" : count + when) + (ticked > 0 ? $" · {ticked} ticked" : "");
      _loadMore.Visibility = _pagedSearch != null && _pagedSearch.Page * _pagedSearch.PageSize < _pagedTotal
          ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Names the spec columns for the family searched and hides columns with no data.</summary>
    private void ConfigureSpecColumns(PassiveFamily? family) {
      (_ratingColumn.Header, _gradeColumn.Header) = family switch {
        PassiveFamily.Resistor => ("Power", "TCR"),
        PassiveFamily.Capacitor => ("Voltage", "Dielectric/ESR"),
        PassiveFamily.Inductor or PassiveFamily.FerriteBead => ("Current", "DCR"),
        _ => ("Rating", "Type/Grade"),
      };
      foreach (var (column, value) in new (GridColumn, Func<ResultRow, string>)[] {
                 (_valueColumn, r => r.Value), (_toleranceColumn, r => r.Tolerance),
                 (_ratingColumn, r => r.Rating), (_gradeColumn, r => r.Grade) }) {
        column.Visible = _rows.Any(r => !string.IsNullOrWhiteSpace(value(r)));
      }
    }

    // ---------------------------------------------------------------------------------------------
    // The searches
    // ---------------------------------------------------------------------------------------------

    private static readonly Regex LcscCode = new Regex(@"^C\d{2,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task<SearchOutcome> GeneralSearchAsync(CancellationToken token) {
      string keyword = _keywordBox.Text?.Trim();
      if (string.IsNullOrEmpty(keyword)) {
        Info("Enter an LCSC part number (e.g. C2040), a manufacturer part number or a keyword.");
        return null;
      }
      // Several LCSC numbers (pasted from a BOM, say): look each one up and tick them all.
      var tokens = Regex.Split(keyword, @"[\s,;]+").Where(t => t.Length > 0).ToList();
      if (tokens.Count > 1 && tokens.All(t => LcscCode.IsMatch(t))) {
        return await CodeListSearchAsync(tokens, token);
      }
      // A part number is wanted whatever its stock or class, so those filters do not apply to it.
      bool isCode = LcscCode.IsMatch(keyword);
      var search = new JlcSearch {
        Keyword = keyword,
        InStockOnly = InStockOnly && !isCode,
        BasicOnly = BasicOnly && !isCode,
        Sort = SortOrder,
        PageSize = PageSize,
      };
      var page = await Task.Run(() => _jlcpcb.SearchAsync(search, token), token);
      if (page.Parts.Count > 0) {
        // An exact LCSC or MPN match goes first.
        var rows = JlcpcbApi.Order(page.Parts, search.Sort)
            .OrderByDescending(p => string.Equals(p.LcscCode, keyword, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(p.Mpn, keyword, StringComparison.OrdinalIgnoreCase))
            .Select(p => ResultRow.FromJlcpcb(p))
            .ToList();
        return new SearchOutcome { Rows = rows, Total = page.Total, Paged = search, ExactCode = isCode ? keyword : null };
      }

      // Not in the JLCPCB library: fall back to EasyEDA's own search.
      var results = await Task.Run(() => _easyeda.SearchProductInfoAsync(keyword, token), token);
      return new SearchOutcome {
        Rows = results.OrderByDescending(p => string.Equals(p.Part, keyword, StringComparison.OrdinalIgnoreCase))
                      .ThenByDescending(p => p.Stock)
                      .Select(ResultRow.FromEasyeda)
                      .ToList(),
        Total = results.Count,
        Live = false,
        ExactCode = isCode ? keyword : null,
      };
    }

    /// <summary>Looks up each LCSC number on its own (a few at a time) and lists the exact matches.</summary>
    private async Task<SearchOutcome> CodeListSearchAsync(List<string> tokens, CancellationToken token) {
      var codes = tokens.Select(t => t.ToUpperInvariant()).Distinct().ToList();
      using var gate = new SemaphoreSlim(2);
      var found = await Task.WhenAll(codes.Select(code => Task.Run(async () => {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try {
          var page = await _jlcpcb.SearchAsync(new JlcSearch {
            Keyword = code,
            InStockOnly = false,
            Sort = JlcSort.StockHighToLow,
            PageSize = 25,
          }, token).ConfigureAwait(false);
          return page.Parts.FirstOrDefault(p => string.Equals(p.LcscCode, code, StringComparison.OrdinalIgnoreCase));
        } finally {
          gate.Release();
        }
      }, token)));
      var missing = codes.Where((code, i) => found[i] == null).ToList();
      var rows = found.Where(p => p != null).Select(p => ResultRow.FromJlcpcb(p)).ToList();
      return new SearchOutcome {
        Rows = rows,
        Total = rows.Count,
        TickAll = true,
        Note = missing.Count == 0 ? null
            : $"Not found in the JLCPCB parts library: {string.Join(", ", missing)}. Search for them one at a time to try EasyEDA's own search.",
      };
    }

    private Task<SearchOutcome> ResistorSearchAsync(CancellationToken token) {
      var query = NewPassiveQuery(PassiveType.Of(PassiveFamily.Resistor)[0], _resValue, _resPackage, _resTolerance);
      if (query == null) {
        return Task.FromResult<SearchOutcome>(null);
      }
      query.MinRating = EngValue.ParseQuantity(Selected(_resPower));
      query.Grade = Selected(_resTcr);
      return PassiveSearchAsync(query, token);
    }

    private Task<SearchOutcome> CapacitorSearchAsync(CancellationToken token) {
      var query = NewPassiveQuery((PassiveType)_capType.SelectedItem, _capValue, _capPackage, _capTolerance);
      if (query == null) {
        return Task.FromResult<SearchOutcome>(null);
      }
      query.MinRating = EngValue.ParseQuantity(Selected(_capVoltage));
      query.Grade = query.Type.HasDielectric ? Selected(_capDielectric) : null;
      return PassiveSearchAsync(query, token);
    }

    private Task<SearchOutcome> InductorSearchAsync(CancellationToken token) {
      var query = NewPassiveQuery((PassiveType)_indType.SelectedItem, _indValue, _indPackage, _indTolerance);
      if (query == null) {
        return Task.FromResult<SearchOutcome>(null);
      }
      query.MinRating = EngValue.ParseQuantity(Selected(_indCurrent));
      return PassiveSearchAsync(query, token);
    }

    private async Task<SearchOutcome> PassiveSearchAsync(PassiveQuery query, CancellationToken token) {
      var parts = await Task.Run(() => _jlcpcb.SearchPassivesAsync(query, MaxPassiveResults, token), token);
      return new SearchOutcome {
        Rows = parts.Select(p => ResultRow.FromJlcpcb(p, query.Family)).ToList(),
        Total = parts.Count,
        Family = query.Family,
      };
    }

    /// <summary>Reads the value, package and tolerance fields shared by the filter tabs.</summary>
    private PassiveQuery NewPassiveQuery(PassiveType type, TextEdit valueBox, ComboBoxEdit package,
                                         ComboBoxEdit tolerance) {
      var query = new PassiveQuery {
        Type = type,
        Package = Selected(package),
        Tolerance = Selected(tolerance),
        InStockOnly = InStockOnly,
        BasicOnly = BasicOnly,
        Sort = SortOrder,
      };
      string text = valueBox.Text?.Trim();
      if (!string.IsNullOrEmpty(text)) {
        query.Value = EngValue.Parse(text);
        if (!query.Value.HasValue) {
          Info($"\"{text}\" is not a value. Try 10k, 4k7, 100R, 100nF, 0.1u, 4u7 or 10uH.");
          return null;
        }
        // A bare "100" for a capacitor almost always means pF, and for an inductor µH.
        bool hasUnit = Regex.IsMatch(text, @"[pnuµμmkMRΩFH]", RegexOptions.CultureInvariant);
        if (!hasUnit && type.Family == PassiveFamily.Capacitor) {
          query.Value *= 1e-12;
        } else if (!hasUnit && type.Family == PassiveFamily.Inductor) {
          query.Value *= 1e-6;
        }
      }
      return query;
    }

    private Task<SearchOutcome> BrowseSearchAsync(CancellationToken token) {
      if (_browseCategory == null) {
        Info("Pick a category first.");
        return Task.FromResult<SearchOutcome>(null);
      }
      var search = new JlcSearch {
        Keyword = _browseKeyword.Text,
        FirstCategory = _browseCategory.Parent?.Name ?? _browseCategory.Name,
        SecondCategory = _browseCategory.Parent != null ? _browseCategory.Name : null,
        Package = Selected(_browsePackage),
        InStockOnly = InStockOnly,
        BasicOnly = BasicOnly,
        Sort = SortOrder,
        PageSize = PageSize,
      };
      return Task.Run(async () => {
        var page = await _jlcpcb.SearchAsync(search, token).ConfigureAwait(false);
        return new SearchOutcome {
          Rows = JlcpcbApi.Order(page.Parts, search.Sort).Select(p => ResultRow.FromJlcpcb(p)).ToList(),
          Total = page.Total,
          Paged = search,
        };
      }, token);
    }

    // ---------------------------------------------------------------------------------------------
    // Category browser
    // ---------------------------------------------------------------------------------------------

    private List<JlcCategory> _categories = new List<JlcCategory>();

    private async Task LoadCategoriesAsync() {
      if (_categoriesRequested) {
        return;
      }
      _categoriesRequested = true;
      try {
        _categories = await Task.Run(() => _jlcpcb.GetCategoriesAsync(_lifetime.Token));
        _groupList.ItemsSource = _categories;
        _groupList.SelectedIndex = 0;
        _categoryFilter.Focus();
      } catch (Exception ex) when (ex is not OperationCanceledException) {
        _categoriesRequested = false;
        _subcategoryHint.Text = $"Could not load the JLCPCB categories: {ex.Message}";
      }
    }

    private void ShowSubcategories() {
      if (!string.IsNullOrWhiteSpace(_categoryFilter.Text)) {
        FilterCategories();
        return;
      }
      var group = _groupList.SelectedItem as JlcCategory;
      FillSubcategoryButtons(group?.Children ?? new List<JlcCategory>(), showParent: false);
      _subcategoryHint.Text = group == null ? "" : $"{group.Name}: pick a sub-category";
    }

    private void FilterCategories() {
      string text = _categoryFilter.Text?.Trim();
      if (string.IsNullOrEmpty(text)) {
        _groupList.ItemsSource = _categories;
        ShowSubcategories();
        return;
      }
      bool Match(JlcCategory c) => c.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
      var matches = _categories.SelectMany(g => g.Children.Where(c => Match(c) || Match(g))).ToList();
      FillSubcategoryButtons(matches, showParent: true);
      _subcategoryHint.Text = matches.Count == 0 ? $"No category matches \"{text}\"" : $"Categories matching \"{text}\"";
    }

    private void FillSubcategoryButtons(IEnumerable<JlcCategory> categories, bool showParent) {
      _subcategoryPanel.Children.Clear();
      foreach (var category in categories.OrderBy(c => showParent ? c.Parent?.Name : "", StringComparer.OrdinalIgnoreCase)
                                         .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)) {
        string label = showParent ? $"{category.Parent?.Name} › {category.Label}" : category.Label;
        var button = new SimpleButton {
          Content = label,
          Height = 26,
          Margin = new Thickness(0, 0, 6, 6),
          Padding = new Thickness(10, 0, 10, 0),
          ToolTip = $"{category.Parent?.Name} › {category.Name}",
        };
        button.Click += async (s, e) => await PickCategoryAsync(category);
        _subcategoryPanel.Children.Add(button);
      }
    }

    private async Task PickCategoryAsync(JlcCategory category) {
      _browseCategory = category;
      _breadcrumb.Text = $"{category.Parent?.Name} › {category.Name}";
      _browseKeyword.Text = "";
      _browsePackage.Text = "";
      ShowPicker(false);
      await RunSearchAsync(BrowseSearchAsync);
      // Offer the packages seen in this category, most common first.
      _browsePackage.ItemsSource = _rows.Where(r => !r.AddToLibrary && !string.IsNullOrEmpty(r.Package))
          .GroupBy(r => r.Package).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
    }

    /// <summary>Shows the category picker, or hides it to give the results more room.</summary>
    private void ShowPicker(bool show) {
      _picker.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
      _categoryFilter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
      _changeCategory.Visibility = show || _browseCategory == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The chosen or typed value of a filter box, or null for "Any".</summary>
    private static string Selected(ComboBoxEdit combo) {
      string text = (combo.Text ?? combo.EditValue?.ToString())?.Trim();
      return string.IsNullOrEmpty(text) || text == "Any" ? null : text;
    }

    private void Info(string message) =>
        MessageBox.Show(this, message, PluginInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Information);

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

        // Multi-part symbols are previewed with the pins of every part in one box.
        List<EeSymbolShape> symbolShapes = null;
        try {
          symbolShapes = SymbolParts.Of(component).SelectMany(p => p.Shapes).ToList();
        } catch (InvalidOperationException) {
          _symbolCanvas.Children.Clear();  // No pins: the import will refuse this part.
        }
        if (symbolShapes != null) {
          SymbolDrawing.DrawComponent(_symbolCanvas, symbolShapes);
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
        // Fetch the EasyEDA part facts and the symbol/footprint JSON (a few at a time: EasyEDA
        // limits bursts). Downloaded parts are kept, so after a failure Add only fetches the rest.
        int done = chosen.Count(r => r.PartInfo != null && r.Component != null);
        var failures = new List<Exception>();
        await Task.WhenAll(chosen.Select(row => Task.Run(async () => {
          try {
            var infoTask = row.PartInfo == null ? _easyeda.GetPartAsync(row.Lcsc, token) : Task.FromResult(row.PartInfo);
            var jsonTask = row.Component == null ? _easyeda.GetComponentJsonAsync(row.Lcsc, token) : Task.FromResult(row.Component);
            await Task.WhenAll(infoTask, jsonTask).ConfigureAwait(false);
            // EasyEDA's product search does not always find a part by its number; the JLCPCB
            // listing has the same facts.
            row.PartInfo = infoTask.Result ?? (row.Jlc != null ? EasyedaApi.FromJlcPart(row.Jlc) : null);
            row.Component = jsonTask.Result;
            int n = Interlocked.Increment(ref done);
            _ = Dispatcher.BeginInvoke(() => _status.Text = $"Downloading part data… {n} of {chosen.Count}");
          } catch (Exception ex) when (ex is not OperationCanceledException) {
            lock (failures) {
              failures.Add(ex);
            }
          }
        }, token)));
        if (failures.Count > 0) {
          int have = chosen.Count(r => r.PartInfo != null && r.Component != null);
          MessageBox.Show(this, $"Downloaded {have} of {chosen.Count} parts. {failures[0].Message}\n\n" +
                                "The parts already downloaded are kept: click Add again to fetch the rest.",
                          PluginInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
          return;
        }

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
            RequestedLcsc = row.Lcsc,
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
      if (Settings.Current.WindowMaximized != (WindowState == WindowState.Maximized)) {
        Settings.Current.WindowMaximized = WindowState == WindowState.Maximized;
        Settings.Current.Save();
      }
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

    private static TextEdit ValueBox(string example) =>
        new TextEdit { Height = 24, Width = 90, NullText = example };

    /// <summary>A package box listing the type's common packages; any other package can be typed.</summary>
    private static ComboBoxEdit PackageCombo(PassiveType type) {
      var combo = new ComboBoxEdit { Width = 150, Height = 24, IsTextEditable = true };
      SetPackages(combo, type);
      return combo;
    }

    private static void SetPackages(ComboBoxEdit combo, PassiveType type) {
      combo.ItemsSource = new[] { "Any" }.Concat(type.Packages).ToList();
      combo.SelectedIndex = 0;
    }

    private static ComboBoxEdit TypeCombo(params PassiveFamily[] families) {
      var combo = new ComboBoxEdit {
        Width = 190,
        Height = 24,
        IsTextEditable = false,
        ItemsSource = PassiveType.All.Where(t => families.Contains(t.Family)).ToList(),
      };
      combo.SelectedIndex = 0;
      return combo;
    }

    private SimpleButton SearchButton(Func<CancellationToken, Task<SearchOutcome>> search) {
      var button = Button("Search", 80);
      button.Click += async (s, e) => await RunSearchAsync(search);
      _searchButtons.Add(button);
      return button;
    }

    private void OnEnter(TextEdit box, Func<CancellationToken, Task<SearchOutcome>> search) {
      box.KeyDown += async (s, e) => {
        if (e.Key == Key.Enter) {
          e.Handled = true;
          await RunSearchAsync(search);
        }
      };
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
