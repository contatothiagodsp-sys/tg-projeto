using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// Declarações nativas geradas pelo CsWin32 (NativeMethods.txt) no lugar das escritas à mão. As chamadas aqui só leem
/// o plano de energia, então rodam em qualquer Windows, inclusive no CI.
/// </summary>
public class NativeInteropTests
{
    /// <summary>[DllImport]/[LibraryImport] escritos à mão hoje. Ao migrar mais funções para o CsWin32, baixe este número.</summary>
    private const int ManualImportCeiling = 111;

    [Fact]
    public void Declaracoes_manuais_so_diminuem()
    {
        int count = Directory.EnumerateFiles(Path.Combine(RepoText.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Sum(p => Regex.Matches(File.ReadAllText(p), @"\b(DllImport|LibraryImport)\(\s*(""|[A-Z][A-Za-z]*\b)").Count);
        Assert.True(count <= ManualImportCeiling,
            $"{count} declarações nativas à mão (teto {ManualImportCeiling}). Declare pelo NativeMethods.txt (CsWin32) em vez de [DllImport].");
    }

    private static Type SharedWindowType()
    {
        Type? shared = typeof(GpuBurn).Assembly.GetType("ThgOptimization.Win32Window", throwOnError: false);
        Assert.NotNull(shared);
        Assert.False(shared!.IsPublic, "Win32Window deve ser interno ao Bench.");
        return shared;
    }

    [Fact]
    public void Interop_de_janela_fica_num_so_arquivo_interno_do_Bench()
    {
        Type shared = SharedWindowType();
        string benchDir = Path.Combine(RepoText.Root, "src", "ThgOptimization.Bench");
        string burn = File.ReadAllText(Path.Combine(benchDir, "GpuBurn.cs"));
        string game = File.ReadAllText(Path.Combine(benchDir, "GpuGameBench.cs"));
        Assert.Single(Regex.Matches(burn, @"\b(DllImport|LibraryImport)\("));
        Assert.Contains("GetClientRect", burn);
        Assert.DoesNotMatch(@"\[(DllImport|LibraryImport)\(", game);
        string source = File.ReadAllText(Path.Combine(benchDir, "Win32Window.cs"));
        int imports = Regex.Matches(source, @"\b(DllImport|LibraryImport)\(").Count;
        Assert.Equal(13, imports);
        Assert.True(shared.IsAbstract && shared.IsSealed, "Win32Window deve ser uma classe estática.");
    }

    [Fact]
    public void Estruturas_e_callback_de_janela_mantem_o_abi()
    {
        Type shared = SharedWindowType();
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        Type wc = shared.GetNestedType("WNDCLASSEX", flags)!;
        Type rect = shared.GetNestedType("RECT", flags)!;
        Type msg = shared.GetNestedType("MSG", flags)!;
        Type wndProc = shared.GetNestedType("WndProc", flags)!;
        Assert.NotNull(wc); Assert.NotNull(rect); Assert.NotNull(msg); Assert.NotNull(wndProc);

        if (IntPtr.Size == 8)
        {
            Assert.Equal(80, Marshal.SizeOf(wc));
            Assert.Equal(48, Marshal.SizeOf(msg));
        }
        else
        {
            Assert.Equal(48, Marshal.SizeOf(wc));
            Assert.Equal(28, Marshal.SizeOf(msg));
        }
        Assert.Equal(16, Marshal.SizeOf(rect));
        Assert.Equal(0, Marshal.OffsetOf(wc, "cbSize").ToInt32());
        Assert.Equal(8, Marshal.OffsetOf(wc, "lpfnWndProc").ToInt32());
        Assert.Equal(0, Marshal.OffsetOf(msg, "hwnd").ToInt32());
        Assert.Equal(IntPtr.Size, Marshal.OffsetOf(msg, "message").ToInt32());

        Assert.True(typeof(MulticastDelegate).IsAssignableFrom(wndProc));
        MethodInfo invoke = wndProc.GetMethod("Invoke")!;
        Assert.Equal(typeof(IntPtr), invoke.ReturnType);
        Assert.Equal(new[] { typeof(IntPtr), typeof(uint), typeof(IntPtr), typeof(IntPtr) },
                     invoke.GetParameters().Select(p => p.ParameterType).ToArray());

        MethodInfo register = shared.GetMethod("RegisterClassExW", flags)!;
        Assert.Equal(typeof(ushort), register.ReturnType);
        Assert.Equal(new[] { wc.MakeByRefType() }, register.GetParameters().Select(p => p.ParameterType).ToArray());
        MethodInfo create = shared.GetMethod("CreateWindowExW", flags)!;
        Assert.Equal(typeof(IntPtr), create.ReturnType);
        Assert.Equal(12, create.GetParameters().Length);
        MethodInfo peek = shared.GetMethod("PeekMessageW", flags)!;
        Assert.Equal(new[] { msg.MakeByRefType(), typeof(IntPtr), typeof(uint), typeof(uint), typeof(uint) },
                     peek.GetParameters().Select(p => p.ParameterType).ToArray());
        MethodInfo destroy = shared.GetMethod("DestroyWindow", flags)!;
        Assert.Equal(new[] { typeof(IntPtr) }, destroy.GetParameters().Select(p => p.ParameterType).ToArray());
        MethodInfo unregister = shared.GetMethod("UnregisterClassW", flags)!;
        Assert.Equal(new[] { typeof(string), typeof(IntPtr) },
                     unregister.GetParameters().Select(p => p.ParameterType).ToArray());
    }

    [Fact]
    public void Mensagens_de_fechamento_e_atalho_sao_tratadas_em_ambos_os_benchmarks()
    {
        const uint WM_CLOSE = 0x0010, WM_KEYDOWN = 0x0100, WM_SYSCOMMAND = 0x0112;
        foreach (object target in new object[] { new GpuBurn(), new GpuGameBench() })
        {
            Type type = target.GetType();
            MethodInfo proc = type.GetMethod("WindowProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo stop = type.GetField("_stop", BindingFlags.Instance | BindingFlags.NonPublic)!;

            Assert.Equal(IntPtr.Zero, (IntPtr)proc.Invoke(target, new object[] { IntPtr.Zero, WM_SYSCOMMAND, (IntPtr)0xF100, IntPtr.Zero })!);
            Assert.False((bool)stop.GetValue(target)!);

            IntPtr ret = (IntPtr)proc.Invoke(target, new object[] { IntPtr.Zero, WM_CLOSE, IntPtr.Zero, IntPtr.Zero })!;
            Assert.Equal(IntPtr.Zero, ret);
            Assert.True((bool)stop.GetValue(target)!);
            if (target is GpuBurn burn) Assert.True(burn.ClosedByUser);

            object second = target is GpuBurn ? new GpuBurn() : new GpuGameBench();
            Type secondType = second.GetType();
            MethodInfo secondProc = secondType.GetMethod("WindowProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
            IntPtr esc = (IntPtr)secondProc.Invoke(second, new object[] { IntPtr.Zero, WM_KEYDOWN, (IntPtr)0x1B, IntPtr.Zero })!;
            Assert.Equal(IntPtr.Zero, esc);
            Assert.True((bool)secondType.GetField("_stop", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(second)!);
        }
    }

    [Fact]
    public void Plano_ativo_aparece_na_lista_com_nome()
    {
        string? active = PowerApi.ActiveScheme();
        Assert.NotNull(active);
        Assert.True(Guid.TryParse(active, out _));
        var schemes = PowerApi.Schemes();
        Assert.NotNull(schemes);
        Assert.Contains(schemes!, s => string.Equals(s.Guid, active, StringComparison.OrdinalIgnoreCase));
        // Nome de fábrica vem como recurso ("@...powrprof.dll,-14") e precisa sair traduzido, nunca com o "@".
        Assert.All(schemes!, s => Assert.False(s.Name.StartsWith('@'), s.Name));
        Assert.Contains(schemes!, s => s.Name.Length > 0);
    }

    [Fact]
    public void Le_o_estado_minimo_do_processador_do_plano_ativo()
    {
        const string processor = "54533251-82be-4824-96c1-47b60b740d00", minState = "893dee8e-2bef-41e0-89c6-b55d0929964c";
        int? ac = PowerApi.ReadAc(null, processor, minState);
        Assert.NotNull(ac);
        Assert.InRange(ac!.Value, 0, 100);
        Assert.Null(PowerApi.ReadAc("não é guid", processor, minState));
    }

    [Fact]
    public void Modern_standby_responde()
    {
        Assert.NotNull(PowerApi.IsModernStandby());
    }
}
