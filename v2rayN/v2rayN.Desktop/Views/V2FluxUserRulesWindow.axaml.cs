using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;

namespace v2rayN.Desktop.Views;

public partial class V2FluxUserRulesWindow : Window
{
    internal V2FluxRulesView Editor => rulesEditor;

    public V2FluxUserRulesWindow() : this(false) { }

    public V2FluxUserRulesWindow(bool globalRules)
    {
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);
        if (globalRules)
            V2FluxLocalization.Watch(this, () => Title = V2FluxLocalization.Get("V2F_S119"));
        Editor.ConfigureDialog(globalRules, () => Close());
        btnCancel.Click += (_, _) => Close();
    }
}
