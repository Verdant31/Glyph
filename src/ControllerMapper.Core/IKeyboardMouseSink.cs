namespace ControllerMapper.Core;

/// <summary>
/// Saida de teclado/mouse do engine. O Core so conhece esta interface; a
/// implementacao concreta (SendInput Win32) vive em ControllerMapper.Drivers.
/// Espelha o que poc/WinInput.cs fazia, atras de uma fronteira testavel.
/// </summary>
public interface IKeyboardMouseSink
{
    /// <summary>KeyDown (down=true) / KeyUp (down=false) de uma tecla.</summary>
    void SendKey(VirtualKey key, bool down);

    /// <summary>Pressiona/solta um botao de mouse.</summary>
    void SendMouseButton(MouseButton button, bool down);

    /// <summary>Movimento relativo do cursor, em pixels.</summary>
    void MoveMouseRelative(int dx, int dy);
}
