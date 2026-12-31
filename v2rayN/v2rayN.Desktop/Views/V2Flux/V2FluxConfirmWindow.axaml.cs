#nullable enable
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxConfirmWindow : Window
{
    public bool Confirmed { get; private set; }

    public V2FluxConfirmWindow()
    {
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);
        btnCancel.Click += (_, _) =>
        {
            Confirmed = false;
            Close(false);
        };
        btnConfirm.Click += (_, _) =>
        {
            Confirmed = true;
            Close(true);
        };
    }

    public V2FluxConfirmWindow(string title, string body, string cancelText, string confirmText) : this()
    {
        Title = title;
        txtTitle.Text = title;
        txtBody.Text = body;
        btnCancel.Content = cancelText;
        btnConfirm.Content = confirmText;
    }

    public static async Task<bool> ShowAsync(Window? owner, string title, string body, string cancelText, string confirmText)
    {
        var dialog = new V2FluxConfirmWindow(title, body, cancelText, confirmText);
        if (owner is not null)
        {
            var result = await dialog.ShowDialog<bool?>(owner);
            return result == true;
        }
        var tcs = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Confirmed);
        dialog.Show();
        return await tcs.Task;
    }
}
