namespace ThgOptimization.Tests;

public class GpuAdapterSelectorTests
{
    private static GpuAdapterCandidate Adapter(string name, ulong dedicatedMb, bool software = false, string identity = "") =>
        new(name, dedicatedMb << 20, software, identity);

    [Fact]
    public void Sem_gpu_devolve_ausencia()
    {
        var r = GpuAdapterSelector.Select(Array.Empty<GpuAdapterCandidate>(), "");
        Assert.Equal(GpuAdapterSelectionStatus.NoGpu, r.Status);
        Assert.Null(r.Adapter);
        Assert.Equal(-1, r.Index);
        Assert.Equal(GpuAdapterSelector.MissingGpuMessage, r.Error);
    }

    [Fact]
    public void So_adaptador_de_software_conta_como_ausencia()
    {
        var r = GpuAdapterSelector.Select(new[] { Adapter("Microsoft Basic Render Driver", 0, software: true) }, "");
        Assert.Equal(GpuAdapterSelectionStatus.NoGpu, r.Status);
        Assert.Null(r.Adapter);
        Assert.Equal(GpuAdapterSelector.OnlySoftwareMessage, r.Error);
    }

    [Fact]
    public void Intel_integrada_unica_e_escolhida_automaticamente()
    {
        var r = GpuAdapterSelector.Select(new[] { Adapter("Intel(R) UHD Graphics 630", 64, identity: "0") }, "");
        Assert.Equal(GpuAdapterSelectionStatus.Automatic, r.Status);
        Assert.Equal("Intel(R) UHD Graphics 630", r.Adapter!.Name);
        Assert.Equal(0, r.Index);
    }

    [Fact]
    public void Notebook_hibrido_escolhe_a_dedicada()
    {
        var list = new[]
        {
            Adapter("Intel(R) UHD Graphics", 128, identity: "0"),
            Adapter("NVIDIA GeForce RTX 4060 Laptop GPU", 8188, identity: "1"),
        };
        var r = GpuAdapterSelector.Select(list, "");
        Assert.Equal(GpuAdapterSelectionStatus.Automatic, r.Status);
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", r.Adapter!.Name);
        Assert.Equal(1, r.Index);
    }

    [Fact]
    public void Duas_placas_do_mesmo_nome_tem_escolha_estavel()
    {
        var a = Adapter("AMD Radeon RX 9070 XT", 16384, identity: "pci:0");
        var b = Adapter("AMD Radeon RX 9070 XT", 16384, identity: "pci:1");

        var r1 = GpuAdapterSelector.Select(new[] { a, b }, "");
        var r2 = GpuAdapterSelector.Select(new[] { b, a }, "");

        Assert.Equal(GpuAdapterSelectionStatus.Automatic, r1.Status);
        Assert.Equal(GpuAdapterSelectionStatus.Automatic, r2.Status);
        Assert.Equal(r1.Adapter!.Identity, r2.Adapter!.Identity);
        Assert.Equal("pci:0", r1.Adapter!.Identity);
    }

    [Fact]
    public void Pedido_explicito_devolve_a_identidade_real()
    {
        var list = new[]
        {
            Adapter("Intel(R) UHD Graphics", 128, identity: "0"),
            Adapter("NVIDIA GeForce RTX 4070", 12288, identity: "1"),
        };
        var r = GpuAdapterSelector.Select(list, "RTX 4070");
        Assert.Equal(GpuAdapterSelectionStatus.Explicit, r.Status);
        Assert.Equal("NVIDIA GeForce RTX 4070", r.Adapter!.Name);
        Assert.Equal(1, r.Index);
    }

    [Fact]
    public void Pedido_explicito_sem_correspondencia_rejeita_em_vez_de_trocar_pela_maior_vram()
    {
        var list = new[]
        {
            Adapter("NVIDIA GeForce RTX 4070", 12288, identity: "0"),
            Adapter("AMD Radeon RX 7800 XT", 16384, identity: "1"),
        };
        var r = GpuAdapterSelector.Select(list, "GPU que nao existe");
        Assert.Equal(GpuAdapterSelectionStatus.ExplicitUnavailable, r.Status);
        Assert.Null(r.Adapter);
        Assert.Equal(-1, r.Index);
        Assert.Contains("GPU que nao existe", r.Error);
    }

    [Fact]
    public void Correspondencia_exata_tem_prioridade_sobre_subcadeia()
    {
        var list = new[]
        {
            Adapter("AMD Radeon RX 9070 XT", 16384, identity: "0"),
            Adapter("AMD Radeon RX 9070", 16384, identity: "1"),
        };
        var r = GpuAdapterSelector.Select(list, "AMD Radeon RX 9070");
        Assert.Equal(GpuAdapterSelectionStatus.Explicit, r.Status);
        Assert.Equal("AMD Radeon RX 9070", r.Adapter!.Name);
        Assert.Equal(1, r.Index);
    }

    [Fact]
    public void Indice_aponta_para_a_lista_original_com_software()
    {
        var list = new[]
        {
            Adapter("Microsoft Basic Render Driver", 0, software: true, identity: "0"),
            Adapter("NVIDIA GeForce RTX 4070", 12288, identity: "1"),
        };
        var r = GpuAdapterSelector.Select(list, "");
        Assert.Equal(GpuAdapterSelectionStatus.Automatic, r.Status);
        Assert.Equal(1, r.Index);
        Assert.Equal("NVIDIA GeForce RTX 4070", r.Adapter!.Name);
    }

    [Fact]
    public void Vram_insuficiente_nao_muda_a_decisao_de_escolha()
    {
        var list = new[]
        {
            Adapter("GPU Antiga 256 MB", 256, identity: "0"),
            Adapter("GPU Nova 8 GB", 8192, identity: "1"),
        };
        var automatico = GpuAdapterSelector.Select(list, "");
        var explicito = GpuAdapterSelector.Select(list, "GPU Antiga 256 MB");

        Assert.Equal("GPU Antiga 256 MB", explicito.Adapter!.Name);
        Assert.Equal(GpuAdapterSelectionStatus.Explicit, explicito.Status);
        Assert.Equal(256UL << 20, explicito.Adapter!.DedicatedVideoMemory);
        Assert.True(explicito.Adapter!.DedicatedVideoMemory < (512UL << 20));
        Assert.Equal("GPU Nova 8 GB", automatico.Adapter!.Name);
    }
}
