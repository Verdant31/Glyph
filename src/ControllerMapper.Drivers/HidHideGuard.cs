using HidSharp;
using Nefarius.Drivers.HidHide;

namespace ControllerMapper.Drivers;

/// <summary>
/// "Device firewall": oculta o DS4 fisico de todos os processos menos o nosso
/// (allowlist do exe + blocklist do instance id), eliminando o input dobrado.
/// Restaura o estado anterior no <see cref="Dispose"/>. Portado de poc/HideExp.cs
/// + a ordem de setup do RemapExp (allowlist do exe ANTES de enumerar, pra se
/// auto-curar de um cloak preso de uma execucao anterior).
/// </summary>
public sealed class HidHideGuard : IDisposable
{
    private readonly HidHideControlService _hh;
    private readonly string _appPath;
    private string _instanceId = "";
    private bool _prevActive;
    private bool _weBlocked;
    private bool _weAllowed;

    public HidHideGuard()
    {
        _hh = new HidHideControlService();
        if (!_hh.IsInstalled)
            throw new InvalidOperationException("HidHide nao instalado. Rode setup.ps1 e reinicie o Windows.");
        _appPath = Environment.ProcessPath ?? "";
    }

    /// <summary>Oculta o controle (VID/PID) de todo mundo menos este processo. Idempotente.</summary>
    public void Hide(ushort vid, ushort pid)
    {
        _prevActive = _hh.IsActive;

        // Allowlist do nosso exe PRIMEIRO: se um cloak ficou preso ativo, ainda
        // enxergamos o controle pra enumerar e nos curamos.
        if (!string.IsNullOrEmpty(_appPath))
        {
            _hh.AddApplicationPath(_appPath, throwIfInvalid: true);
            _weAllowed = true;
        }

        var dev = DeviceList.Local.GetHidDevices()
            .FirstOrDefault(d => d.VendorID == vid && d.ProductID == pid)
            ?? throw new InvalidOperationException($"Controle nao encontrado pra ocultar (VID_{vid:X4} PID_{pid:X4}).");

        _instanceId = PathToInstanceId(dev.GetFileSystemName());
        if (string.IsNullOrEmpty(_instanceId)
            || !_instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
            || _instanceId.Length < "HID\\VID_0000&PID_0000\\X".Length)
            throw new InvalidOperationException($"Instance ID derivado parece invalido: '{_instanceId}'.");

        if (!_hh.BlockedInstanceIds.Contains(_instanceId))
        {
            _hh.AddBlockedInstanceId(_instanceId);
            _weBlocked = true;
        }
        _hh.IsActive = true;
    }

    public void Dispose()
    {
        try
        {
            if (_weBlocked) _hh.RemoveBlockedInstanceId(_instanceId);
            if (_weAllowed && !string.IsNullOrEmpty(_appPath)) _hh.RemoveApplicationPath(_appPath);
            _hh.IsActive = _prevActive;
        }
        catch { /* best-effort: GUI do HidHide desfaz se algo travar */ }
    }

    // Device path do HidSharp -> Device Instance ID que o HidHide espera.
    //   USB: \\?\HID#VID_054C&PID_09CC#7&abc&0&0000#{guid} -> HID\VID_054C&PID_09CC\7&ABC&0&0000
    //   BT : tem DOIS GUIDs (service no meio + interface no fim); cortar pelo ULTIMO '{'.
    internal static string PathToInstanceId(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string s = path;
        if (s.StartsWith(@"\\?\") || s.StartsWith(@"\\.\")) s = s.Substring(4);

        int brace = s.LastIndexOf('{');
        if (brace > 0)
        {
            int hash = s.LastIndexOf('#', brace);
            if (hash >= 0) s = s.Substring(0, hash);
        }
        return s.Replace('#', '\\').ToUpperInvariant();
    }
}
