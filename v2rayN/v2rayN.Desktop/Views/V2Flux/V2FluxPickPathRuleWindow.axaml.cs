#nullable enable
using v2rayN.Desktop.Common;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using V2Flux.Core;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxPickPathRuleWindow : Window
{
    private readonly bool _folderMode;
    private UserRule? _currentRule;

    public UserRule? ResultRule { get; private set; }

    // Avalonia XAML loader requires a public parameterless constructor.
    public V2FluxPickPathRuleWindow() : this(folderMode: false)
    {
    }

    public V2FluxPickPathRuleWindow(bool folderMode)
    {
        _folderMode = folderMode;
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);

        cmbPolicy.ItemsSource = new[] { "DIRECT", "PROXY", "REJECT" };
        cmbPolicy.SelectedIndex = 0;

        cmbMatchType.ItemsSource = new[] { PickedPathRuleBuilder.MatchByName, PickedPathRuleBuilder.MatchByPath };
        cmbMatchType.SelectedIndex = 0;

        RefreshLabels();
        Loc.Watch(this, () =>
        {
            RefreshLabels();
            UpdatePreview();
        });

        txtPath.TextChanged += (_, _) => UpdatePreview();
        cmbPolicy.SelectionChanged += (_, _) => UpdatePreview();
        cmbMatchType.SelectionChanged += (_, _) => UpdatePreview();
        btnBrowse.Click += BtnBrowse_Click;
        btnCancel.Click += (_, _) => Close(false);
        btnConfirm.Click += BtnConfirm_Click;

        UpdatePreview();
    }

    private void RefreshLabels()
    {
        if (_folderMode)
        {
            Title = Loc.Get("V2F_AddFolderRule");
            txtKicker.Text = Loc.Get("V2F_ChooseFolder");
            txtTitle.Text = Loc.Get("V2F_AddFolderRule");
            txtSubtitle.Text = Loc.Get("V2F_FolderHint");
            txtPathLabel.Text = Loc.Get("V2F_FolderPath");
            txtPath.PlaceholderText = @"C:\Games\Steam";
            cmbMatchType.IsVisible = false;
            badgeFolderType.IsVisible = true;
        }
        else
        {
            Title = Loc.Get("V2F_S092");
            txtKicker.Text = Loc.Get("V2F_S091");
            txtTitle.Text = Loc.Get("V2F_S092");
            txtSubtitle.Text = Loc.Get("V2F_ProgramHint");
            txtPathLabel.Text = Loc.Get("V2F_S094");
            txtPath.PlaceholderText = @"C:\Program Files\App\app.exe";
            cmbMatchType.IsVisible = true;
            badgeFolderType.IsVisible = false;
        }
    }

    private void BtnBrowse_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        if (_folderMode)
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.Get("V2F_PickFolder"),
                AllowMultiple = false,
            });
            if (folders.Count > 0)
            {
                var item = folders[0];
                txtPath.Text = item.TryGetLocalPath() ?? item.Path.LocalPath;
            }
            return;
        }

        var fileTypes = OperatingSystem.IsWindows()
            ? new List<FilePickerFileType>
            {
                new(Loc.Get("V2F_Programs")) { Patterns = ["*.exe"] },
                FilePickerFileTypes.All,
            }
            : new List<FilePickerFileType> { FilePickerFileTypes.All };

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("V2F_PickProgram"),
            AllowMultiple = false,
            FileTypeFilter = fileTypes,
        });
        if (files.Count > 0)
        {
            var item = files[0];
            txtPath.Text = item.TryGetLocalPath() ?? item.Path.LocalPath;
        }
    });

    private void UpdatePreview()
    {
        var rawPath = txtPath.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawPath))
        {
            _currentRule = null;
            txtPreview.Text = Loc.Get("V2F_S099");
            txtValidation.IsVisible = false;
            txtValidation.Text = string.Empty;
            btnConfirm.IsEnabled = false;
            return;
        }

        var policy = cmbPolicy.SelectedItem as string ?? "DIRECT";
        var rule = _folderMode
            ? PickedPathRuleBuilder.BuildFolderRule(rawPath, policy)
            : PickedPathRuleBuilder.BuildAppRule(
                rawPath,
                cmbMatchType.SelectedItem as string ?? PickedPathRuleBuilder.MatchByName,
                policy);

        _currentRule = rule;
        txtPreview.Text = PickedPathRuleBuilder.ToLine(rule);

        var error = UserRulesDocument.Validate(rule);
        txtValidation.IsVisible = error is not null;
        txtValidation.Text = error ?? string.Empty;
        btnConfirm.IsEnabled = error is null;
    }

    private void BtnConfirm_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentRule is null)
        {
            return;
        }
        ResultRule = _currentRule;
        Close(true);
    }
}
