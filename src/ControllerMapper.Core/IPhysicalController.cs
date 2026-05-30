namespace ControllerMapper.Core;

/// <summary>
/// Fonte de entrada fisica: produz frames <see cref="PhysicalState"/> ja
/// normalizados. O Core so conhece esta interface; a implementacao concreta
/// (leitor DS4 via HID) vive em ControllerMapper.Drivers e cuida de
/// decode/calibracao/deadzone/reabertura do stream.
/// </summary>
public interface IPhysicalController : IDisposable
{
    /// <summary>Localiza e abre o controle, calibrando os centros. Lanca se nao achar/abrir.</summary>
    void Open();

    /// <summary>
    /// Tenta ler o proximo frame. Retorna true com um <paramref name="state"/> valido;
    /// false em timeout/estagnacao (o chamador segue o loop). Reabre o stream por dentro.
    /// </summary>
    bool TryReadState(out PhysicalState state);
}
