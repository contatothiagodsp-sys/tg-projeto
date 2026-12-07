using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace ThgOptimization;

/// <summary>Aba OC: ajustes da GPU (NVML), verificador de estabilidade e guia de overclock na BIOS.</summary>
public partial class MainWindow
{
    public sealed record GuideStep(string Number, string Title, string Where, string Text);

    private uint? _ocClockCap;
    private uint? _ocPendingCap;
    private CancellationTokenSource? _ocCts;
    private bool _ocRunning;

    private nint OcGpu
    {
        get
        {
            foreach (var g in _gpus)
                if (g.NvmlHandle != IntPtr.Zero) return g.NvmlHandle;
            return IntPtr.Zero;
        }
    }

    private void InitOc()
    {
        nint ocGpu = OcGpu;
        OcGpuTitle.Text = ((_gpus.Count > 0) ? ("GPU · " + GameCatalog.ShortGpuName(_gpus[0].Name).ToUpperInvariant()) : "GPU");
        if (ocGpu == IntPtr.Zero)
        {
            OcGpuState.Text = _gpus.Count > 0
                ? Core.Oc.OcSetupAdvisor.GpuAdvice(_gpus[0].Name)
                : "Ajustes automáticos disponíveis só para placas NVIDIA (via NVML oficial).";
            Slider ocPower = OcPower;
            bool isEnabled = (BtnOcApply.IsEnabled = false);
            ocPower.IsEnabled = isEnabled;
        }
        else
        {
            (uint, uint)? tuple = Nvml.PowerConstraintsMw(ocGpu);
            if (tuple.HasValue && tuple.Value.Item1 > 0 && tuple.Value.Item2 > tuple.Value.Item1)
            {
                (uint, uint) valueOrDefault = tuple.GetValueOrDefault();
                OcPower.IsEnabled = true;
                OcPower.Minimum = (double)valueOrDefault.Item1 / 1000.0;
                OcPower.Maximum = (double)valueOrDefault.Item2 / 1000.0;
            }
            else
            {
                OcPower.IsEnabled = false;
            }
            uint? num = Nvml.PowerLimitMw(ocGpu);
            if (num.HasValue)
            {
                uint valueOrDefault2 = num.GetValueOrDefault();
                OcPower.Value = (double)valueOrDefault2 / 1000.0;
            }
            uint valueOrDefault3 = Nvml.MaxClock(ocGpu, 0).GetValueOrDefault(3000u);
            OcClockPanel.Children.Clear();
            _ocClockCap ??= Core.Oc.OcClockState.RestoredCap(_settings.OcAppliedCapMhz, _settings.OcAppliedCapAtUtc,
                                                             DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
            var choices = new List<(string Label, uint? Cap)> { ("Sem teto", null) };
            // Clock máximo baixo demais (leitura estranha do driver): a subtração daria a volta no uint e pediria um teto absurdo.
            if (valueOrDefault3 > MinClockForCaps)
            {
                choices.Add(($"Leve · {valueOrDefault3 - 300} MHz", valueOrDefault3 - 300));
                choices.Add(($"Equilibrado · {valueOrDefault3 - 500} MHz", valueOrDefault3 - 500));
                choices.Add(($"Econômico · {valueOrDefault3 - 800} MHz", valueOrDefault3 - 800));
            }
            int selected = Core.Oc.OcClockState.SelectedChip(choices.Select(c => c.Cap).ToList(), _ocClockCap);
            if (selected < 0) // teto de um perfil salvo, fora das opções desta placa
            {
                choices.Add(($"Em uso · {_ocClockCap} MHz", _ocClockCap));
                selected = choices.Count - 1;
            }
            _ocPendingCap = choices[selected].Cap;
            for (int i = 0; i < choices.Count; i++) Chip(choices[i].Label, choices[i].Cap, on: i == selected);
            UpdateOcGpuState();
        }
        UpdateOcSetupCard();
        BuildOcProfiles();
        BuildOcGuide();
        UpdateOcHistory();
        UpdateRecentErrors();
        void Chip(string label, uint? cap, bool on)
        {
            RadioButton radioButton = new RadioButton
            {
                Content = label,
                GroupName = "OcClock",
                Style = (Style)FindResource("Chip"),
                IsChecked = on
            };
            radioButton.Checked += delegate
            {
                _ocPendingCap = cap;
            };
            OcClockPanel.Children.Add(radioButton);
        }
    }

    private const uint MinClockForCaps = 1000;

    /// <summary>Recomendação para este hardware. Só leitura: o que é experimental não é chamado daqui (ver Core.Oc.OcGate).</summary>
    private async void UpdateOcSetupCard()
    {
        string cpu = _cpuName, gpu = _gpus.Count > 0 ? _gpus[0].Name : "";
        OcSetupCpu.Text = "CPU · " + Core.Oc.OcSetupAdvisor.CpuAdvice(cpu);
        OcSetupGpu.Text = "GPU · " + Core.Oc.OcSetupAdvisor.GpuAdvice(gpu);
        try
        {
            var backends = await Task.Run(Core.Oc.OcSetupAdvisor.ProbeBackends);
            OcSetupBackends.Text = "Neste PC: " + Core.Oc.OcSetupAdvisor.BackendSummary(backends);
        }
        catch { OcSetupBackends.Text = ""; }
    }

    private void MigrateOcRisk()
    {
        string? id = Core.Oc.OcRisk.MigratedId(_settings.OcRiskAccepted, _settings.OcRiskHardwareId, OcHardwareId);
        if (id == _settings.OcRiskHardwareId) return;
        _settings.OcRiskHardwareId = id;
        _settings.Save();
    }

    private string OcHardwareId => _gpus.Count > 0 ? Core.Oc.OcRisk.HardwareId(_gpus[0].Vendor, _gpus[0].Name) : "";

    /// <summary>Primeira vez que o usuário aplica um ajuste nesta placa: aviso de garantia. O perfil automático não pergunta: sem aceite para a placa atual, ele não aplica.</summary>
    private bool ConfirmOcRisk()
    {
        MigrateOcRisk();
        if (Core.Oc.OcRisk.IsAccepted(_settings.OcRiskAccepted, _settings.OcRiskHardwareId, OcHardwareId)) return true;
        if (!ThgDialog.Confirm("Antes de ajustar a placa de vídeo",
                               "Mudar limites de energia e clocks pode causar instabilidade e perda de dados, e alguns fabricantes não cobrem danos por overclock na garantia. " +
                               "Os ajustes voltam ao padrão ao reiniciar. Quer continuar, por sua conta e risco?",
                               "Entendi, continuar", "Cancelar", MessageBoxImage.Warning)) return false;
        _settings.OcRiskAccepted = true;
        _settings.OcRiskHardwareId = OcHardwareId;
        _settings.Save();
        return true;
    }

    private void UpdateOcGpuState()
    {
        nint ocGpu = OcGpu;
        if (ocGpu != IntPtr.Zero)
        {
            uint? num = Nvml.PowerLimitMw(ocGpu);
            object obj;
            if (num.HasValue)
            {
                uint valueOrDefault = num.GetValueOrDefault();
                obj = $"{(double)valueOrDefault / 1000.0:0} W";
            }
            else
            {
                obj = "—";
            }
            string value = (string)obj;
            num = Nvml.PowerDefaultMw(ocGpu);
            object obj2;
            if (num.HasValue)
            {
                uint valueOrDefault2 = num.GetValueOrDefault();
                obj2 = $"{(double)valueOrDefault2 / 1000.0:0} W";
            }
            else
            {
                obj2 = "—";
            }
            string value2 = (string)obj2;
            TextBlock ocGpuState = OcGpuState;
            string obj3 = $"Limite de energia atual {value} (padrão {value2}) · teto de clock: ";
            num = _ocClockCap;
            object obj4;
            if (num.HasValue)
            {
                uint valueOrDefault3 = num.GetValueOrDefault();
                obj4 = $"{valueOrDefault3} MHz";
            }
            else
            {
                obj4 = "nenhum";
            }
            num = Nvml.Clock(ocGpu, 0);
            object obj5;
            if (num.HasValue)
            {
                uint valueOrDefault4 = num.GetValueOrDefault();
                obj5 = $"{valueOrDefault4} MHz";
            }
            else
            {
                obj5 = "—";
            }
            ocGpuState.Text = obj3 + (string?)obj4 + " · clock máximo atual: " + (string?)obj5;
        }
    }

    private void OcPower_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OcPowerValue != null)
        {
            OcPowerValue.Text = $"{OcPower.Value:0} W";
        }
    }

    private void BtnOcApply_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmOcRisk()) ApplyOcNow();
    }

    /// <summary>Tudo ou nada: ver Core.Oc.GpuOcTransaction. "Aplicado" só aparece depois de ler de volta o que foi pedido.</summary>
    private async void ApplyOcNow()
    {
        nint ocGpu = OcGpu;
        if (ocGpu == IntPtr.Zero || !RequireAdmin())
        {
            return;
        }
        uint requestedMw = (uint)(OcPower.Value * 1000.0);
        uint? cap = _ocPendingCap, previousCap = _ocClockCap;
        BtnOcApply.IsEnabled = false;
        OcWatchdog.Arm(); // se o PC travar nos próximos 30 minutos, o perfil não é reaplicado sozinho
        try
        {
            var outcome = await Task.Run(() => Core.Oc.GpuOcTransaction.Apply(new Core.Oc.NvmlGpuTuningDevice(ocGpu), requestedMw, cap, previousCap));
            if (outcome.Applied)
            {
                _ocClockCap = cap;
                RememberOcCap(cap);
                Infrastructure.AppLog.Info("oc", outcome.Message);
                OcGpuResult.Text = outcome.Message + " Rode o verificador para confirmar a estabilidade.";
            }
            else
            {
                if (outcome.Restored) OcWatchdog.Disarm(); // nada ficou valendo: um travamento agora não teria vindo deste ajuste
                Infrastructure.AppLog.Error("oc", outcome.Message);
                OcGpuResult.Text = outcome.Message;
            }
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("oc", ex);
            OcGpuResult.Text = "Erro ao aplicar: " + ex.Message;
        }
        finally
        {
            BtnOcApply.IsEnabled = true;
            UpdateOcGpuState();
        }
    }

    private void RememberOcCap(uint? cap)
    {
        _settings.OcAppliedCapMhz = cap;
        _settings.OcAppliedCapAtUtc = cap != null ? DateTime.UtcNow : null;
        _settings.Save();
    }

    private void BtnOcReset_Click(object sender, RoutedEventArgs e)
    {
        nint ocGpu = OcGpu;
        if (ocGpu == IntPtr.Zero || !RequireAdmin())
        {
            return;
        }
        uint? num = Nvml.PowerDefaultMw(ocGpu);
        int num2;
        if (num.HasValue)
        {
            uint valueOrDefault = num.GetValueOrDefault();
            num2 = Nvml.SetPowerLimitMw(ocGpu, valueOrDefault);
        }
        else
        {
            num2 = 3;
        }
        int code = num2;
        int num3 = Nvml.ResetGpuClocks(ocGpu);
        num = Nvml.PowerDefaultMw(ocGpu);
        if (num.HasValue)
        {
            uint valueOrDefault2 = num.GetValueOrDefault();
            OcPower.Value = (double)valueOrDefault2 / 1000.0;
        }
        foreach (RadioButton item in OcClockPanel.Children.OfType<RadioButton>())
        {
            item.IsChecked = item.Content as string == "Sem teto";
        }
        if (num3 == 0)
        {
            _ocClockCap = null;
            RememberOcCap(null);
        }
        var (complete, message) = OcWatchdog.DescribeReset(code, num3, Nvml.Explain);
        // Tudo de volta: um travamento depois disto não veio de um ajuste. Parcial: o aviso fica, porque parte do ajuste continua valendo.
        if (complete) OcWatchdog.Disarm();
        OcGpuResult.Text = message;
        UpdateOcGpuState();
    }

    /// <summary>O registro de eventos pode levar segundos num PC com muitos erros: a leitura fica fora da janela.</summary>
    private async void UpdateRecentErrors()
    {
        try
        {
            HardwareErrors hardwareErrors = await Task.Run(() => OcCheck.ErrorsSince(DateTime.Now.AddDays(-7.0)));
            OcRecentErrors.Text = ((hardwareErrors.Error != null) ? ("Não foi possível ler o registro: " + hardwareErrors.Error) : ((hardwareErrors.Total == 0) ? "Nenhum erro de hardware nem reinício do driver de vídeo nos últimos 7 dias." : $"Últimos 7 dias: {hardwareErrors.Whea} erros WHEA · {hardwareErrors.GpuResets} reinícios do driver de vídeo.\nÚltimo: {hardwareErrors.LastDetail}"));
        }
        catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
    }

    private void UpdateOcHistory()
    {
        List<BenchRecord> source = _settings.CopyList(s => s.BenchRecords.Where((BenchRecord r) => r.Test == "oc"));
        OcHistory.ItemsSource = source.Select((BenchRecord r) => new MeterItem($"{r.Date:dd/MM HH:mm}", r.Summary, r.Score)).ToList();
    }

    private async void BtnOcCheck_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("oc", RunOcCheckAsync, ex => OcStatus.Text = "A verificação parou: " + Err(ex));

    private async Task RunOcCheckAsync()
    {
        if (_ocRunning)
        {
            _ocCts?.Cancel();
            return;
        }
        if (TestRunning || AnyBenchRunning)
        {
            OcStatus.Text = "Termine o outro teste antes.";
            return;
        }
        string text = CheckedTag(OcTargetPanel) ?? "cpu";
        bool flag = ((text == "cpu" || text == "both") ? true : false);
        bool cpu = flag;
        flag = ((text == "gpu" || text == "both") ? true : false);
        bool gpu = flag;
        TimeSpan duration = TimeSpan.FromMinutes(int.Parse(CheckedTag(OcDurPanel) ?? "15"));
        string label = ((OcLabel.Text.Trim().Length > 0) ? OcLabel.Text.Trim() : "sem descrição");
        _ocCts = new CancellationTokenSource();
        CancellationToken ct = _ocCts.Token;
        _ocRunning = true;
        BtnOcCheck.Content = "CANCELAR";
        BtnOcCheck.Style = (Style)FindResource("OutlineButton");
        OcVerdictCard.Visibility = Visibility.Collapsed;
        StackPanel ocTargetPanel = OcTargetPanel;
        flag = (OcDurPanel.IsEnabled = false);
        ocTargetPanel.IsEnabled = flag;
        DateTime start = DateTime.Now;
        double? cpuScore = null;
        double? gpuScore = null;
        float maxCpu = 0f;
        float maxGpu = 0f;
        double sumCpuW = 0.0;
        double sumGpuW = 0.0;
        int nCpuW = 0;
        int nGpuW = 0;
        string? fail = null;
        StressTester stress = new StressTester();
        GpuBurn burn = new GpuBurn();
        try
        {
            if (cpu)
            {
                OcStatus.Text = "Medindo a nota da CPU (render multi-core)…";
                BenchResult benchResult = await Task.Run(() => EnsureBenchRenderer().Run(Environment.ProcessorCount, TimeSpan.Zero, ct), ct);
                if (!ct.IsCancellationRequested)
                {
                    cpuScore = benchResult.Score;
                }
            }
            if (gpu && !ct.IsCancellationRequested)
            {
                OcStatus.Text = "Medindo a nota da GPU (cena de jogo, 30 s)…";
                GpuGameBench gb = new GpuGameBench
                {
                    Duration = TimeSpan.FromSeconds(30.0),
                    AdapterName = ((_gpus.Count > 0) ? _gpus[0].Name : "")
                };
                GpuBenchActive = true;
                using (ct.Register(gb.Cancel))
                {
                    GpuGameResult? gpuGameResult = await Task.Factory.StartNew((Func<GpuGameResult?>)gb.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    if (gpuGameResult != null)
                    {
                        gpuScore = gpuGameResult.Score;
                    }
                    else if (!gb.Cancelled)
                    {
                        fail = "a cena de GPU falhou (" + gb.Error + ")";
                    }
                }
                GpuBenchActive = false;
            }
            if (fail == null && !ct.IsCancellationRequested)
            {
                if (cpu)
                {
                    stress.Start(cpu: true, ram: true);
                }
                if (gpu)
                {
                    burn.Start(new GpuBurnSettings
                    {
                        Width = 1920,
                        Height = 1080,
                        Msaa = 4,
                        Shells = 128,
                        Iterations = 48,
                        AdapterName = ((_gpus.Count > 0) ? _gpus[0].Name : "")
                    });
                }
                Stopwatch sw = Stopwatch.StartNew();
                float cw = default(float);
                float gw = default(float);
                while (sw.Elapsed < duration && !ct.IsCancellationRequested)
                {
                    await Task.Delay(1000);
                    float? cpuTemperature = _monitor.CpuTemperature;
                    float? num = MainGpuTemp();
                    if (cpuTemperature.HasValue)
                    {
                        float valueOrDefault = cpuTemperature.GetValueOrDefault();
                        maxCpu = Math.Max(maxCpu, valueOrDefault);
                    }
                    if (num.HasValue)
                    {
                        float valueOrDefault2 = num.GetValueOrDefault();
                        maxGpu = Math.Max(maxGpu, valueOrDefault2);
                    }
                    float? cpuPower = _monitor.CpuPower;
                    int num2;
                    if (cpuPower.HasValue)
                    {
                        cw = cpuPower.GetValueOrDefault();
                        num2 = 1;
                    }
                    else
                    {
                        num2 = 0;
                    }
                    if (((uint)num2 & (cpu ? 1u : 0u)) != 0)
                    {
                        sumCpuW += (double)cw;
                        nCpuW++;
                    }
                    cpuPower = MainGpuPower();
                    int num3;
                    if (cpuPower.HasValue)
                    {
                        gw = cpuPower.GetValueOrDefault();
                        num3 = 1;
                    }
                    else
                    {
                        num3 = 0;
                    }
                    if (((uint)num3 & (gpu ? 1u : 0u)) != 0)
                    {
                        sumGpuW += (double)gw;
                        nGpuW++;
                    }
                    OcProgress.ScaleX = sw.Elapsed / duration;
                    OcStatus.Text = $"Stress {((cpu && gpu) ? "CPU + RAM + GPU" : (cpu ? "CPU + RAM" : "GPU"))} · {sw.Elapsed:mm\\:ss} de {duration:mm\\:ss} · máx. CPU {((maxCpu > 0f) ? $"{maxCpu:0} °C" : "—")} · máx. GPU {((maxGpu > 0f) ? $"{maxGpu:0} °C" : "—")}";
                    if (cpu && cpuTemperature >= 95f)
                    {
                        fail = $"CPU chegou a {cpuTemperature:0} °C (limite de segurança 95 °C)";
                        break;
                    }
                    if (gpu && num >= 88f)
                    {
                        fail = $"GPU chegou a {num:0} °C (limite de segurança 88 °C)";
                        break;
                    }
                    if (cpu && stress.MemoryErrors > 0)
                    {
                        fail = $"{stress.MemoryErrors} erros de memória (RAM/EXPO instável)";
                        break;
                    }
                    if (gpu && !burn.Running)
                    {
                        fail = ((burn.Error != null) ? ("a GPU falhou (" + burn.Error + ")") : "a janela do teste de GPU foi fechada");
                        break;
                    }
                    if ((int)sw.Elapsed.TotalSeconds % 5 == 0)
                    {
                        HardwareErrors hardwareErrors = await Task.Run(() => OcCheck.ErrorsSince(start)); // o registro de eventos pode levar segundos
                        if (hardwareErrors.Total > 0)
                        {
                            fail = $"o Windows registrou {hardwareErrors.Whea} erros WHEA e {hardwareErrors.GpuResets} reinícios do driver de vídeo";
                            break;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            stress.Stop();
            burn.Stop();
            GpuBenchActive = false;
            // No finally: uma falha fora do hardware (WMI, registro de eventos) não deixa a página presa em "CANCELAR".
            _ocRunning = false;
            DisposeCts(ref _ocCts);
            BtnOcCheck.Content = "INICIAR VERIFICAÇÃO";
            BtnOcCheck.Style = (Style)FindResource("PrimaryButton");
            OcDurPanel.IsEnabled = OcTargetPanel.IsEnabled = true;
            OcProgress.ScaleX = 0.0;
        }
        if (ct.IsCancellationRequested && fail == null)
        {
            OcStatus.Text = "Verificação cancelada.";
            return;
        }
        HardwareErrors hardwareErrors2 = await Task.Run(() => OcCheck.ErrorsSince(start));
        if (fail == null && hardwareErrors2.Total > 0)
        {
            fail = $"o Windows registrou {hardwareErrors2.Whea} erros WHEA e {hardwareErrors2.GpuResets} reinícios do driver de vídeo";
        }
        if (fail != null && OcGpu != IntPtr.Zero && (_ocClockCap != null || System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Folder, "oc_applying.lock"))))
        {
            try
            {
                if (Nvml.PowerDefaultMw(OcGpu) is uint defPw) Nvml.SetPowerLimitMw(OcGpu, defPw);
                if (Nvml.ResetGpuClocks(OcGpu) == 0) { _ocClockCap = null; RememberOcCap(null); }
                OcWatchdog.Disarm();
                fail += " (ajuste de GPU revertido automaticamente para segurança)";
            }
            catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
        }
        bool flag4 = fail == null;
        OcStatus.Text = $"Concluído em {DateTime.Now - start:mm\\:ss}.";
        OcVerdict.Text = (flag4 ? "ESTÁVEL" : "INSTÁVEL");
        OcVerdictWhy.Text = (flag4 ? $"Nenhum erro em {duration.TotalMinutes:0} min de stress. Para Curve Optimizer, use o PC normalmente por um dia e confira os erros recentes." : ("Motivo: " + fail + ". Volte um passo no ajuste e teste de novo."));
        SetCardAlert(OcVerdictCard, OcVerdictLed, !flag4, "LineStrong");
        List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("Configuração", label)
        };
        if (cpuScore.HasValue)
        {
            double valueOrDefault3 = cpuScore.GetValueOrDefault();
            list.Add(new KeyValuePair<string, string>("Nota CPU (render)", $"{valueOrDefault3:N0} pts"));
        }
        if (gpuScore.HasValue)
        {
            double valueOrDefault4 = gpuScore.GetValueOrDefault();
            list.Add(new KeyValuePair<string, string>("Nota GPU (cena)", $"{valueOrDefault4:N0} pts"));
        }
        if (maxCpu > 0f)
        {
            list.Add(new KeyValuePair<string, string>("Temp. máx. CPU", $"{maxCpu:0} °C"));
        }
        if (maxGpu > 0f)
        {
            list.Add(new KeyValuePair<string, string>("Temp. máx. GPU", $"{maxGpu:0} °C"));
        }
        if (nCpuW > 0)
        {
            list.Add(new KeyValuePair<string, string>("Consumo médio CPU", $"{sumCpuW / (double)nCpuW:0} W"));
        }
        if (nGpuW > 0)
        {
            list.Add(new KeyValuePair<string, string>("Consumo médio GPU", $"{sumGpuW / (double)nGpuW:0} W"));
        }
        list.Add(new KeyValuePair<string, string>("Erros WHEA / resets de vídeo", $"{hardwareErrors2.Whea} / {hardwareErrors2.GpuResets}"));
        OcResult.ItemsSource = list;
        OcVerdictCard.Visibility = Visibility.Visible;
        string?[] obj = new string?[5]
        {
            flag4 ? "estável" : "INSTÁVEL",
            " · ",
            label,
            null,
            null
        };
        object obj2;
        if (cpuScore.HasValue)
        {
            double valueOrDefault5 = cpuScore.GetValueOrDefault();
            obj2 = $" · CPU {valueOrDefault5:N0}";
        }
        else
        {
            obj2 = "";
        }
        obj[3] = (string)obj2;
        object obj3;
        if (gpuScore.HasValue)
        {
            double valueOrDefault6 = gpuScore.GetValueOrDefault();
            obj3 = $" · GPU {valueOrDefault6:N0}";
        }
        else
        {
            obj3 = "";
        }
        obj[4] = (string)obj3;
        string summary = string.Concat(obj);
        var record = new BenchRecord(DateTime.Now, "oc", flag4 ? 1.0 : 0.15, summary);
        _settings.Mutate(() => _settings.BenchRecords.Insert(0, record));
        _settings.Save();
        UpdateOcHistory();
        UpdateRecentErrors();
    }

    private async void BuildOcGuide()
    {
        try
        {
            (string Maker, string Model) tuple = await Task.Run(OcCheck.Motherboard); // WMI: fora da janela
            string item = tuple.Maker;
            string item2 = tuple.Model;
            bool flag = item.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase);
            bool flag2 = item.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
            bool flag3 = item.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) || item.Contains("MSI", StringComparison.OrdinalIgnoreCase);
            string text = GameCatalog.ShortCpuName(_cpuName);
            bool num = _cpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
            string text2 = ((flag ? "Gigabyte" : (item.Split(' ').FirstOrDefault() ?? "")) + " " + item2).Trim();
            OcGuideTitle.Text = "GUIA: OVERCLOCK NA BIOS · " + text2.ToUpperInvariant() + " · " + text.ToUpperInvariant();
            OcGuideIntro.Text = "Faça uma mudança por vez e rode o verificador depois de cada uma. Os menus podem mudar um pouco com a versão da BIOS. Valores são pontos de partida seguros, não garantia: cada chip é diferente.";
            string text3 = (flag ? "Tweaker → Advanced CPU Settings → Precision Boost Overdrive  (ou Settings → AMD Overclocking)" : (flag2 ? "Advanced → AMD Overclocking → Precision Boost Overdrive  (ou AI Tweaker → PBO)" : (flag3 ? "OC → Advanced CPU Configuration → AMD Overclocking → Precision Boost Overdrive" : "Advanced → AMD Overclocking → Precision Boost Overdrive")));
            string where = (flag ? "Tweaker → Extreme Memory Profile (X.M.P.) → EXPO1" : (flag2 ? "AI Tweaker → Ai Overclock Tuner → EXPO I" : (flag3 ? "OC → A-XMP/EXPO → Profile 1" : "procure EXPO / XMP no menu de memória")));
            List<GuideStep> list = new List<GuideStep>
            {
                new GuideStep("0", "Antes de começar", flag ? "Save & Exit → Save Profiles" : "Save & Exit → Save Profile", "Salve o perfil atual da BIOS. Se o PC não ligar depois de um ajuste, espere 3 tentativas (muitas placas voltam sozinhas) ou limpe a CMOS (jumper CLR_CMOS na placa ou tirando a bateria por 1 minuto)."),
                new GuideStep("1", "Ative o perfil da memória (EXPO)", where, "É o maior ganho em jogos para a maioria dos PCs: a RAM sai do padrão lento e vai para a velocidade da etiqueta. Teste: verificador \"CPU + RAM\" por 15 min (o teste de RAM acusa erro se o perfil não for estável).")
            };
            if (num)
            {
                list.Add(new GuideStep("2", "Precision Boost Overdrive (PBO)", text3, "Precision Boost Overdrive → Advanced. PBO Limits → Motherboard. Isso libera os limites de energia para o boost durar mais. Teste com o verificador."));
                list.Add(new GuideStep("3", "Curve Optimizer (undervolt da CPU)", text3 + " → Curve Optimizer", "All Cores → Negative → 10. Teste. Se passar, tente 15, 20, 25… até falhar; volte 5 a partir de onde falhou. No " + text + " costuma ficar entre -15 e -30. Instabilidade de Curve Optimizer aparece muito em uso leve: use o PC normalmente por um dia e veja \"Erros de hardware recentes\" aqui — erro WHEA = volte um passo."));
                list.Add(new GuideStep("4", "Max CPU Boost Clock Override (opcional)", text3, "Depois do Curve Optimizer estável: +100 MHz, teste; depois +200 MHz. Ganho pequeno; pode exigir reduzir o Curve Optimizer."));
                list.Add(new GuideStep("5", "Alternativa fria: Eco Mode", text3 + " → Eco Mode", "Em vez de mais desempenho: limita a CPU a 65 W (ou 105 W). Perde ~5–10% em tarefas pesadas multi-core, quase nada em jogos, e roda bem mais frio e silencioso."));
            }
            else
            {
                list.Add(new GuideStep("2", "Processador Intel", "Tweaker / Ai Tweaker / OC → CPU", "Para Intel, prefira undervolt (offset negativo de tensão) e limites de energia (PL1/PL2) em vez de aumentar multiplicadores. Teste cada passo com o verificador."));
            }
            OcGuide.ItemsSource = list;
        }
        catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
    }

    // ---------------- perfis e proteção ----------------

    private void BuildOcProfiles()
    {
        OcProfiles.Children.Clear();
        if (OcGpu == IntPtr.Zero) return;
        WrapPanel Row(string label)
        {
            OcProfiles.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 4) });
            var w = new WrapPanel(); OcProfiles.Children.Add(w); return w;
        }
        var save = Row("Salvar o ajuste atual em");
        var load = Row("Carregar e aplicar");
        for (int i = 0; i < 5; i++)
        {
            int k = i;
            var p = _settings.OcProfiles.ElementAtOrDefault(k);
            var bs = new Button { Content = $"PERFIL {k + 1}", Style = (Style)FindResource("OutlineButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), FontSize = 11 };
            bs.Click += (_, _) =>
            {
                var saved = new OcProfile(Math.Round(OcPower.Value), _ocPendingCap);
                _settings.Mutate(() =>
                {
                    while (_settings.OcProfiles.Count < 5) _settings.OcProfiles.Add(null);
                    _settings.OcProfiles[k] = saved;
                });
                _settings.Save(); BuildOcProfiles();
                OcGpuResult.Text = $"Perfil {k + 1} salvo.";
            };
            save.Children.Add(bs);
            var bl = new Button { Content = p == null ? $"{k + 1}: vazio" : $"{k + 1}: {p.PowerW:0} W · {(p.CapMhz is uint c ? $"{c} MHz" : "sem teto")}",
                                  Style = (Style)FindResource("OutlineButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), FontSize = 11, IsEnabled = p != null };
            bl.Click += (_, _) => { if (ConfirmOcRisk()) ApplyOcProfile(k); };
            load.Children.Add(bl);
        }
        var auto = new CheckBox { Margin = new Thickness(0, 6, 0, 0), IsChecked = _settings.OcAutoProfile >= 0,
                                  Content = new TextBlock { Text = "Aplicar o perfil 1 ao abrir o tHg (cancelado sozinho se o PC travar ou o driver de vídeo cair depois de um ajuste)", TextWrapping = TextWrapping.Wrap } };
        auto.Click += (_, _) => { _settings.OcAutoProfile = auto.IsChecked == true ? 0 : -1; _settings.Save(); };
        OcProfiles.Children.Add(auto);
    }

    private void ApplyOcProfile(int k)
    {
        if (_settings.OcProfiles.ElementAtOrDefault(k) is not OcProfile p) return;
        OcPower.Value = Math.Clamp(p.PowerW, OcPower.Minimum, OcPower.Maximum);
        _ocPendingCap = p.CapMhz;
        ApplyOcNow();
    }

    /// <summary>Chamado quando a placa NVIDIA é detectada: reaplica o perfil, a não ser que o último ajuste tenha travado o PC.</summary>
    private async void AutoApplyOcProfile()
    {
        try
        {
            if (_settings.OcAutoProfile < 0 || OcGpu == IntPtr.Zero) return;
            string? why = await Task.Run(OcWatchdog.BlockReason);
            if (_exiting || OcGpu == IntPtr.Zero) return;
            if (why != null)
            {
                _settings.OcAutoProfile = -1; _settings.Save();
                Toast("Overclock não reaplicado", why + " O perfil automático foi desligado: confira os ajustes na página OC.", "");
                return;
            }
            MigrateOcRisk();
            if (!Core.Oc.OcRisk.IsAccepted(_settings.OcRiskAccepted, _settings.OcRiskHardwareId, OcHardwareId))
            {
                _settings.OcAutoProfile = -1; _settings.Save();
                Toast("Overclock não reaplicado", "A placa de vídeo mudou desde o último aceite do aviso. O perfil automático foi desligado: aplique pela página OC.", "");
                return;
            }
            ApplyOcProfile(_settings.OcAutoProfile);
        }
        catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
    }
}

/// <summary>
/// Proteção do overclock: antes de aplicar, grava um aviso na pasta protegida; se o tHg seguir rodando 30 minutos sem
/// erro, ou fechar normalmente, o aviso é apagado. Se o PC reiniciar no meio (aviso ainda lá), se houver desligamento inesperado
/// (Kernel-Power 41) ou erro do driver de vídeo recente (TDR / evento 4101 do "Display" / LiveKernelEvent), o perfil não é reaplicado na próxima abertura.
/// </summary>
public static class OcWatchdog
{
    /// <summary>Um ajuste instável costuma cair só com o jogo aberto, não nos primeiros minutos.</summary>
    internal static readonly TimeSpan ClearAfter = TimeSpan.FromMinutes(30);
    private const string Last24Hours = "TimeCreated[timediff(@SystemTime) <= 86400000]";
    internal const string UnexpectedShutdownQuery = "*[System[(EventID=41) and Provider[@Name='Microsoft-Windows-Kernel-Power'] and " + Last24Hours + "]]";
    internal const string DriverResetQuery = "*[System[(Provider[@Name='Display'] and EventID=4101) and " + Last24Hours + "]]";

    private static string LockPath => System.IO.Path.Combine(AppSettings.Folder, "oc_applying.lock");
    private static System.Threading.Timer? _clear;

    public static void Arm()
    {
        try { System.IO.File.WriteAllText(LockPath, DateTime.Now.ToString("o")); } catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
        _clear?.Dispose();
        _clear = new System.Threading.Timer(_ => DeleteLock(LockPath), null, ClearAfter, System.Threading.Timeout.InfiniteTimeSpan);
    }

    /// <summary>Ajuste que não ficou valendo, ou tHg fechado normalmente: o aviso não tem mais o que avisar.</summary>
    public static void Disarm()
    {
        _clear?.Dispose();
        _clear = null;
        DeleteLock(LockPath);
    }

    private static void DeleteLock(string path)
    {
        try { System.IO.File.Delete(path); } catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
    }

    /// <summary>Texto do reset com o resultado de cada parte. Complete = energia e clock voltaram ao padrão.</summary>
    /// <param name="explain">Motivo de um código NVML; null = deu certo.</param>
    internal static (bool Complete, string Message) DescribeReset(int powerCode, int clockCode, Func<int, string?> explain)
    {
        string? power = explain(powerCode), clock = explain(clockCode);
        if (power == null && clock == null) return (true, "GPU de volta ao padrão de fábrica.");
        return (false, "Restauração parcial. " +
                       (power == null ? "Limite de energia: de volta ao padrão. " : $"Limite de energia: {power}. ") +
                       (clock == null ? "Clock: de volta ao padrão." : $"Clock: {clock}."));
    }

    public static string? BlockReason() => BlockReason(LockPath, HasEvent);

    /// <param name="hasEvent">Procura no log System. Sem conseguir ler, responde false: o aviso em disco continua valendo por conta própria.</param>
    internal static string? BlockReason(string lockPath, Func<string, bool> hasEvent)
    {
        if (System.IO.File.Exists(lockPath))
        {
            DeleteLock(lockPath);
            return "O PC reiniciou ou travou logo depois do último ajuste de overclock.";
        }
        if (hasEvent(UnexpectedShutdownQuery)) return "O PC reiniciou inesperadamente nas últimas 24 horas (Kernel-Power 41).";
        if (hasEvent(DriverResetQuery)) return "O driver de vídeo parou de responder e foi recuperado nas últimas 24 horas (TDR).";
        return null;
    }

    private static bool HasEvent(string query)
    {
        try
        {
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, query);
            using var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q);
            if (r.ReadEvent() is not { } ev) return false;
            ev.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("oc", ex);
            return false;
        }
    }
}
