namespace ThgOptimization.Views.Pages;

/// <summary>Contrato comum para páginas carregadas sob demanda no Avalonia.</summary>
public interface ILazyPage
{
    void OnActivated();
    void OnTick();
}
