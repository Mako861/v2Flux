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

        cmbPolicy.ItemsSource = new[] { "DIRECT", "PROXY", "REJECT" };
        cmbPolicy.SelectedIndex = 0;

        cmbMatchType.ItemsSource = new[] { PickedPathRuleBuilder.MatchByName, PickedPathRuleBuilder.MatchByPath };
        cmbMatchType.SelectedIndex = 0;

        if (_folderMode)
        {
            Title = "Добавить правило для папки";
            txtKicker.Text = "ВЫБОР ПАПКИ";
            txtTitle.Text = "Добавить правило для папки";
            txtSubtitle.Text = "Правило применится ко всем процессам, запущенным из выбранной папки и её подпапок.";
            txtPathLabel.Text = "Путь к папке";
            txtPath.PlaceholderText = @"C:\Games\Steam";
            cmbMatchType.IsVisible = false;
            badgeFolderType.IsVisible = true;
        }
        else
        {
            Title = "Добавить правило для программы";
            txtKicker.Text = "ВЫБОР ПРОГРАММЫ";
            txtTitle.Text = "Добавить правило для программы";
            txtSubtitle.Text = "Выберите исполняемый файл приложения через системный диалог или вставьте путь вручную.";
            txtPathLabel.Text = "Путь к программе";
            txtPath.PlaceholderText = @"C:\Program Files\App\app.exe";
            cmbMatchType.IsVisible = true;
            badgeFolderType.IsVisible = false;
        }

        txtPath.TextChanged += (_, _) => UpdatePreview();
        cmbPolicy.SelectionChanged += (_, _) => UpdatePreview();
        cmbMatchType.SelectionChanged += (_, _) => UpdatePreview();
        btnBrowse.Click += BtnBrowse_Click;
        btnCancel.Click += (_, _) => Close(false);
        btnConfirm.Click += BtnConfirm_Click;

        UpdatePreview();
    }

    private async void BtnBrowse_Click(object? sender, RoutedEventArgs e)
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
                Title = "Выберите папку с программами",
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
                new("Программы (*.exe)") { Patterns = ["*.exe"] },
                FilePickerFileTypes.All,
            }
            : new List<FilePickerFileType> { FilePickerFileTypes.All };

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите программу",
            AllowMultiple = false,
            FileTypeFilter = fileTypes,
        });
        if (files.Count > 0)
        {
            var item = files[0];
            txtPath.Text = item.TryGetLocalPath() ?? item.Path.LocalPath;
        }
    }

    private void UpdatePreview()
    {
        var rawPath = txtPath.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawPath))
        {
            _currentRule = null;
            txtPreview.Text = "Укажите путь, чтобы увидеть итоговую строку правила.";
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
