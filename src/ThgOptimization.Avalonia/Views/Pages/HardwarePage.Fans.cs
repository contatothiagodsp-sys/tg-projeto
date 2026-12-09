using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ThgOptimization.Services;
using ThgOptimization.Views.Controls;

namespace ThgOptimization.Views.Pages;

/// <summary>Meu PC › Fans: uma linha por saída, com curva pronta ou personalizada, fonte de temperatura e teste de 10 s.</summary>
public partial class HardwarePage
{
    private readonly List<(FanChannelView View, FanCurveEditorControl Editor, TextBlock Live, TextBlock Want)> _fanRows = new();
    private bool _fansHooked;

    private async void ShowFans()
    {
        if (_ctx?.Fans is not { } fans) return;
        if (!_fansHooked)
        {
            _fansHooked = true;
            fans.ChannelsChanged += () => { if (PanelFans.IsVisible) RenderFans(); };
        }
        if (!fans.SensorsOpen)
        {
            TxtFanStatus.Text = "Lendo o hardware… abra esta aba de novo em alguns segundos.";
            return;
        }
        if (fans.Channels.Count == 0) TxtFanStatus.Text = "Procurando saídas de fan…";
        await fans.EnsureAsync();
        RenderFans();
    }

    private void RenderFans()
    {
        if (_ctx?.Fans is not { } fans) return;
        FanList.Children.Clear();
        _fanRows.Clear();
        TxtFanStatus.Text = fans.Channels.Count == 0
            ? "Nenhuma saída de fan controlável foi encontrada. Notebooks e algumas placas (principalmente Gigabyte) não liberam o controle; " +
              "fans em hubs (Lian Li, Corsair) só obedecem pelo hub. Sem o driver PawnIO, a placa-mãe também não aparece."
            : $"{fans.Channels.Count} saída(s) encontrada(s). Fans em hubs da Lian Li ou Corsair só obedecem daqui com o hub em \"sincronizar com a placa-mãe\" (MB Sync).";

        foreach (var v in fans.Channels)
        {
            var view = v;
            var card = new Border
            {
                Background = (IBrush?)this.FindResource("Bg"),
                BorderBrush = (IBrush?)this.FindResource("Line"),
                BorderThickness = new(1),
                CornerRadius = new(10),
                Padding = new(14),
            };
            var sp = new StackPanel { Spacing = 8 };

            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            head.Children.Add(new TextBlock { Text = v.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 12, 0) });
            var live = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Classes = { "Muted" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(live, 1);
            head.Children.Add(live);
            sp.Children.Add(head);

            sp.Children.Add(Caption("Curva"));
            sp.Children.Add(Chips(FanCurves.Presets, () => view.Preset, k =>
            {
                view.Preset = k;
                fans.Save();
                RenderFans();
            }));
            sp.Children.Add(Caption("Temperatura que manda"));
            sp.Children.Add(Chips(FanCurves.Sources, () => view.Source, k => { view.Source = k; fans.Save(); }));

            var editor = new FanCurveEditorControl { Height = 200, IsEnabled = v.Preset != "bios" };
            editor.CurveText = string.Join(", ", FanCurves.Curve(new FanChannelSettings { Preset = v.Preset == "bios" ? "custom" : v.Preset, Custom = v.Custom })
                .Select(p => FormattableString.Invariant($"{p.T:0}:{p.P:0}")));
            editor.CurveChanged += text =>
            {
                bool presetChanged = view.Preset != "custom";
                view.Custom = text;
                view.Preset = "custom";
                fans.Save();
                if (presetChanged) Avalonia.Threading.Dispatcher.UIThread.Post(RenderFans);
            };
            sp.Children.Add(Caption(v.Preset == "bios"
                ? "Escolha uma curva acima para editar. Na BIOS, o tHg não mexe nesta saída."
                : "Arraste os pontos. A curva vale na hora e fica salva."));
            sp.Children.Add(editor);

            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var want = new TextBlock { Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
            bottom.Children.Add(want);
            var test = new Button { Classes = { "Subtle" }, Content = "Testar 10 s", IsEnabled = v.Preset != "bios" };
            ToolTip.SetTip(test, "Aplica a curva do editor por 10 s sem salvar, para ouvir a diferença. Depois volta como estava.");
            test.Click += async (_, _) =>
            {
                test.IsEnabled = false;
                test.Content = "Testando…";
                try { await fans.TestCurveAsync(view, editor.CurveText); }
                finally { test.Content = "Testar 10 s"; test.IsEnabled = view.Preset != "bios"; }
            };
            Grid.SetColumn(test, 1);
            bottom.Children.Add(test);
            sp.Children.Add(bottom);

            card.Child = sp;
            FanList.Children.Add(card);
            _fanRows.Add((v, editor, live, want));
        }
        UpdateFanRows();
    }

    /// <summary>Texto ao vivo e linha da temperatura em cada editor: só com a aba aberta, sem ler hardware (o motor já leu).</summary>
    private void UpdateFanRows()
    {
        if (_ctx == null || _fanRows.Count == 0) return;
        float? cpu = _ctx.Monitor.CpuTemperature, gpu = _ctx.Monitor.GpuTemperature;
        foreach (var (view, editor, live, want) in _fanRows)
        {
            live.Text = view.Live.Length > 0 ? view.Live : view.Preset == "bios" ? "BIOS" : "…";
            float? t = view.Source switch { "gpu" => gpu, "cpu" => cpu, _ => cpu is float c && gpu is float g ? Math.Max(c, g) : cpu ?? gpu };
            editor.CurrentTempC = t;
            want.Text = view.Preset == "bios"
                ? ""
                : t is float temp ? $"Agora: {temp:0} °C · a curva pede {FanCurves.Eval(FanCurves.ParseCustom(editor.CurveText), temp):0}%" : "Sem leitura de temperatura: a saída fica em 100% por segurança.";
        }
        if (_ctx.Fans?.SensorUnavailable == true)
            TxtFanStatus.Text = "Sensores sem leitura: as curvas estão suspensas e o controle voltou à BIOS até a leitura voltar.";
    }

    private static TextBlock Caption(string t) => new() { Text = t, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };

    private static WrapPanel Chips((string Key, string Label)[] options, Func<string> current, Action<string> pick)
    {
        var wp = new WrapPanel();
        var buttons = new List<(Button B, string Key)>();
        void Mark()
        {
            string cur = current();
            foreach (var (b, k) in buttons)
            {
                b.Classes.Remove("Active");
                if (k == cur) b.Classes.Add("Active");
            }
        }
        foreach (var (key, label) in options)
        {
            var b = new Button { Classes = { "FilterChip" }, Content = label, Margin = new(0, 0, 6, 6) };
            string k = key;
            b.Click += (_, _) => { pick(k); Mark(); };
            buttons.Add((b, key));
            wp.Children.Add(b);
        }
        Mark();
        return wp;
    }
}
