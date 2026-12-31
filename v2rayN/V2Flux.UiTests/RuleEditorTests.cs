using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaloniaEdit;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class RuleEditorTests
{
    [Test]
    public async Task GuidGenerationChangesOnlyTheRequestedProtocol()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var window = new V2FluxAddServerWindow();
            try
            {
                var first = window.FindControl<TextBox>("txtId")!;
                var second = window.FindControl<TextBox>("txtId5")!;
                first.Text = "first";
                second.Text = "second";
                window.FindControl<Button>("btnGUID")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (first.Text == "first" || second.Text != "second") throw new InvalidOperationException();
                var saved = first.Text;
                window.FindControl<Button>("btnGUID5")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (first.Text != saved || second.Text == "second") throw new InvalidOperationException();
            }
            finally { window.Close(); }
        });
    }

    [Test]
    public async Task RawDraftsRetainInvalidTextAndIndependentUndoOnExternalChange()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = ServiceLib.Handler.Data.ConfigTextHandler.Config.V2FluxItem;
            var original = settings.UserRulesText;
            var editor = new V2FluxRulesView();
            var host = new Window { Content = editor };
            void Click(string name) => editor.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                host.Show();
                var raw = editor.FindControl<TextEditor>("txtRawEditor")!;
                Click("btnToggleRaw");
                raw.Text = "unfinished";
                raw.Document.Insert(raw.Text.Length, "!");
                Click("btnSetGlobal");
                Click("btnToggleRaw");
                raw.Text = "other";
                raw.Document.Insert(raw.Text.Length, "?");
                settings.UserRulesText = "# external";
                Click("btnSetRules");
                if (raw.Text != "unfinished!") throw new InvalidOperationException("Draft overwritten");
                raw.Document.UndoStack.Undo();
                if (raw.Text != "unfinished") throw new InvalidOperationException("Lost rule history");
                Click("btnSetGlobal");
                raw.Document.UndoStack.Undo();
                if (raw.Text != "other") throw new InvalidOperationException("Lost global history");
            }
            finally
            {
                settings.UserRulesText = original;
                host.Close();
            }
        });
    }

    [Test]
    public async Task ExportTruncatesAndPropagatesCloseFailure()
    {
        var stream = new MemoryStream(new byte[64]);
        await V2FluxRulesView.WriteExportAsync(stream, "short");
        await Assert.That(stream.CanWrite).IsFalse();
        await Assert.That(stream.ToArray().Length).IsEqualTo(5);
        var failed = false;
        try { await V2FluxRulesView.WriteExportAsync(new BrokenStream(), "test"); }
        catch (IOException) { failed = true; }
        await Assert.That(failed).IsTrue();
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask DisposeAsync() => ValueTask.FromException(new IOException());
    }

    [Test]
    public async Task ExitRunsBothRemainingStepsOnError()
    {
        var steps = "";
        await V2FluxUiAction.ExitAsync(
            () => Task.FromException(new IOException()),
            () => { steps += "exit"; throw new IOException(); },
            () => steps += "shutdown");
        await Assert.That(steps).IsEqualTo("exitshutdown");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InvalidRawTextStaysEditableInBothEditors(bool dialog)
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var window = dialog ? new V2FluxUserRulesWindow() : null;
            var editor = window?.Editor ?? new V2FluxRulesView();
            var host = window ?? new Window { Content = editor, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var toggle = editor.FindControl<Button>("btnToggleRaw")!;
                if (toggle.Classes.Contains("v2f-btn-accent") || !toggle.Classes.Contains("v2f-btn-ghost"))
                {
                    throw new InvalidOperationException("btnToggleRaw must use ghost style in Table mode.");
                }
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!toggle.Classes.Contains("v2f-btn-accent") || toggle.Classes.Contains("v2f-btn-ghost"))
                {
                    throw new InvalidOperationException("btnToggleRaw must use accent style in Raw mode.");
                }
                var raw = editor.FindControl<TextEditor>("txtRawEditor")!;
                var save = editor.FindControl<Button>("btnSave")!;
                var error = editor.FindControl<TextBlock>("txtError")!;
                const string invalid = "not a rule";
                raw.Text = invalid;
                error.Text = string.Empty;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!host.IsVisible || !save.IsEnabled || raw.Text != invalid || string.IsNullOrWhiteSpace(error.Text))
                {
                    throw new InvalidOperationException("The editor must retain invalid text and allow another save.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task AddRuleDialogAndHelpButtonExistAndPlacementUpdatesRule()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var editor = new V2FluxRulesView();
            var host = new Window { Content = editor, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var grid = editor.FindControl<DataGrid>("gridRules")!;
                var btnAddRule = editor.FindControl<Button>("btnAddRule");
                var btnRulesHelp = editor.FindControl<Button>("btnRulesHelp");
                if (btnAddRule is null || btnRulesHelp is null)
                {
                    throw new InvalidOperationException("btnAddRule and btnRulesHelp must exist in V2FluxRulesView.");
                }

                var dialog = new V2FluxAddRuleWindow();
                var confirm = dialog.FindControl<Button>("btnConfirm")!;
                if (confirm.IsEnabled)
                {
                    throw new InvalidOperationException("V2FluxAddRuleWindow must disable confirm while value is empty.");
                }
                dialog.Close();

                editor.AddNewRule(V2Flux.Core.UserRulePlacement.Top);
                if (grid.SelectedItem is not RuleRow topRow || topRow.Placement != V2Flux.Core.UserRulePlacement.Top)
                {
                    throw new InvalidOperationException("Adding a Top rule must select it with Top placement.");
                }

                editor.AddNewRule(V2Flux.Core.UserRulePlacement.Bottom);
                if (grid.SelectedItem is not RuleRow bottomRow || bottomRow.Placement != V2Flux.Core.UserRulePlacement.Bottom)
                {
                    throw new InvalidOperationException("Adding a Bottom rule must select it with Bottom placement.");
                }

                bottomRow.PlacementIndex = 0;
                if (bottomRow.Placement != V2Flux.Core.UserRulePlacement.Top || bottomRow.Entry.Rule!.Placement != V2Flux.Core.UserRulePlacement.Top)
                {
                    throw new InvalidOperationException("Changing PlacementIndex must update the underlying rule placement.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task ProcessPickerIsTallerHidesWindowsSystemProcessesByDefaultAndConnectionsHasStatusBanner()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            if (!V2FluxProcessRuleActions.IsSystemProcessPath(@"C:\Windows\System32\svchost.exe")
                || !V2FluxProcessRuleActions.IsSystemProcessPath(@"c:/windows/explorer.exe")
                || V2FluxProcessRuleActions.IsSystemProcessPath(@"C:\Program Files\App\app.exe")
                || V2FluxProcessRuleActions.IsSystemProcessPath(@"C:\WindowsApps\app.exe")
                || V2FluxProcessRuleActions.IsSystemProcessPath(null))
            {
                throw new InvalidOperationException("IsSystemProcessPath must match only C:\\Windows paths.");
            }

            var picker = new V2FluxPickProcessWindow();
            try
            {
                if (picker.Height < 700)
                {
                    throw new InvalidOperationException($"Expected picker Height >= 700, got {picker.Height}.");
                }
                var chkHideSystem = picker.FindControl<CheckBox>("chkHideSystem")!;
                var lstProcesses = picker.FindControl<ListBox>("lstProcesses")!;
                if (chkHideSystem.IsChecked != true)
                {
                    throw new InvalidOperationException("chkHideSystem must be checked by default.");
                }

                picker.SetProcessesForTest([
                    new RunningProcessEntry("svchost.exe", @"C:\Windows\System32\svchost.exe", @"C:\Windows\System32", 3),
                    new RunningProcessEntry("explorer.exe", @"c:/windows/explorer.exe", @"C:\Windows", 1),
                    new RunningProcessEntry("app.exe", @"C:\Program Files\App\app.exe", @"C:\Program Files\App", 1),
                ]);

                var visibleDefault = ((System.Collections.IEnumerable)lstProcesses.ItemsSource!).Cast<RunningProcessEntry>().ToList();
                if (visibleDefault.Count != 1 || visibleDefault[0].Name != "app.exe")
                {
                    throw new InvalidOperationException($"Expected only non-system process when hidden, got {visibleDefault.Count}.");
                }

                chkHideSystem.IsChecked = false;
                var visibleAll = ((System.Collections.IEnumerable)lstProcesses.ItemsSource!).Cast<RunningProcessEntry>().ToList();
                if (visibleAll.Count != 3)
                {
                    throw new InvalidOperationException($"Expected all 3 processes when unchecked, got {visibleAll.Count}.");
                }
            }
            finally
            {
                picker.Close();
            }

            var connections = new ClashConnectionsView();
            var brd = connections.FindControl<Border>("brdConnRuleStatus");
            var txt = connections.FindControl<TextBlock>("txtConnRuleStatus");
            if (brd is null || txt is null)
            {
                throw new InvalidOperationException("ClashConnectionsView must contain brdConnRuleStatus and txtConnRuleStatus.");
            }
        });
    }

    [Test]
    public async Task RulesViewReloadsWhenPersistedRulesChangeWhileDetached()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var v2FluxItem = ServiceLib.Handler.Data.ConfigTextHandler.Config.V2FluxItem ??= new();
            var originalRules = v2FluxItem.UserRulesText;
            var host = new Window { Width = 1280, Height = 800 };
            try
            {
                v2FluxItem.UserRulesText = string.Empty;
                var editor = new V2FluxRulesView();
                host.Content = editor;
                host.Show();
                host.UpdateLayout();

                // Detach view (simulating switching to Connections tab).
                host.Content = null;
                host.UpdateLayout();

                // Simulate persisted rule update written externally.
                v2FluxItem.UserRulesText = @"PROCESS-PATH,C:\Apps\demo.exe,PROXY";

                // Re-attach view (simulating switching back to Rules tab).
                host.Content = editor;
                host.UpdateLayout();

                var grid = editor.FindControl<DataGrid>("gridRules")!;
                var rows = ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<RuleRow>().ToList();
                if (!rows.Any(r => string.Equals(r.Value, @"C:\Apps\demo.exe", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("V2FluxRulesView must reload persisted rules when re-attached after external change.");
                }
            }
            finally
            {
                v2FluxItem.UserRulesText = originalRules;
                host.Close();
            }
        });
    }

    [Test]
    public async Task ActiveProfileRulesWindowDisplaysAndFiltersEntries()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var empty = new V2FluxProfileRulesWindow();
            try
            {
                empty.Show();
                empty.UpdateLayout();
                var emptyCopy = empty.FindControl<Button>("btnCopyRules")!;
                if (emptyCopy.IsEnabled)
                {
                    throw new InvalidOperationException("btnCopyRules must be disabled when snapshot is null.");
                }
            }
            finally
            {
                empty.Close();
            }

            var snapshot = new ServiceLib.V2Flux.ActiveProfileRulesSnapshot(
                "TestProfile",
                FromRunningPlan: true,
                Incomplete: false,
                Rules:
                [
                    new(1, "DNS", "IP-CIDR", "1.1.1.1/32", "PROXY", "no-resolve", false),
                    new(0, "User", "MARKER", "USER_UP_RULES", string.Empty, string.Empty, true),
                    new(2, "RU", "DOMAIN-SUFFIX", "yandex.ru", "DIRECT", string.Empty, false),
                    new(3, "Ads", "GEOSITE", "category-ads-all", "REJECT", string.Empty, false),
                ],
                Skipped: ["rule X skipped"],
                Warnings: []);

            var window = new V2FluxProfileRulesWindow(snapshot);
            try
            {
                window.Show();
                window.UpdateLayout();

                var grid = window.FindControl<DataGrid>("gridProfileRules")!;
                var search = window.FindControl<TextBox>("txtSearch")!;
                var policy = window.FindControl<ComboBox>("cmbPolicyFilter")!;
                var notes = window.FindControl<Border>("brdNotes")!;
                if (!notes.IsVisible)
                {
                    throw new InvalidOperationException("Notes banner must be visible when snapshot has skipped entries.");
                }

                var allRows = ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<ProfileRuleRow>().ToList();
                if (allRows.Count != 4)
                {
                    throw new InvalidOperationException($"Expected 4 rows, got {allRows.Count}.");
                }

                policy.SelectedIndex = 2; // DIRECT
                var directRows = ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<ProfileRuleRow>().ToList();
                if (directRows.Count != 1 || directRows[0].Value != "yandex.ru")
                {
                    throw new InvalidOperationException("DIRECT filter must return only yandex.ru.");
                }

                policy.SelectedIndex = 4; // Markers
                var markerRows = ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<ProfileRuleRow>().ToList();
                if (markerRows.Count != 1 || !markerRows[0].IsMarker || markerRows[0].Value != "USER_UP_RULES")
                {
                    throw new InvalidOperationException("Marker filter must return only USER_UP_RULES.");
                }

                policy.SelectedIndex = 0; // All
                search.Text = "1.1.1.1";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var searchRows = ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<ProfileRuleRow>().ToList();
                if (searchRows.Count != 1 || searchRows[0].Flags != "no-resolve")
                {
                    throw new InvalidOperationException($"Search filter must match 1.1.1.1 with no-resolve flag (got {searchRows.Count}).");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }
}
