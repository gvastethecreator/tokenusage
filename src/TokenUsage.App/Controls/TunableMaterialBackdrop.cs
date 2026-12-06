using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.Controls;

/// <summary>One controller for one window, with the default activation/theme configuration.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The controller is disposed when the window disconnects the backdrop.")]
internal sealed partial class TunableMaterialBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _acrylic;
    private MicaController? _mica;
    private SystemBackdropConfiguration? _configuration;
    private readonly bool _forceInputActive;
    private int _amount;

    public TunableMaterialBackdrop(BackdropType type, int amount, bool forceInputActive)
    {
        Type = type;
        _amount = amount;
        _forceInputActive = forceInputActive;
    }

    public BackdropType Type { get; }
    public int Amount
    {
        get => _amount;
        set
        {
            if (_amount == value) return;
            _amount = value;
            Tune();
        }
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        _configuration = GetDefaultSystemBackdropConfiguration(target, root);
        if (_forceInputActive) _configuration.IsInputActive = true;
        if (Type is BackdropType.Acrylic or BackdropType.AcrylicThin)
        {
            _acrylic = new DesktopAcrylicController();
            Tune();
            _acrylic.AddSystemBackdropTarget(target);
            _acrylic.SetSystemBackdropConfiguration(_configuration);
        }
        else
        {
            _mica = new MicaController();
            Tune();
            _mica.AddSystemBackdropTarget(target);
            _mica.SetSystemBackdropConfiguration(_configuration);
        }
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        if (target is not null) base.OnDefaultSystemBackdropConfigurationChanged(target, root);
        if (_forceInputActive && _configuration is not null) _configuration.IsInputActive = true;
        Tune();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        _acrylic?.RemoveSystemBackdropTarget(target);
        _acrylic?.Dispose();
        _mica?.RemoveSystemBackdropTarget(target);
        _mica?.Dispose();
        _acrylic = null;
        _mica = null;
        _configuration = null;
    }

    private void Tune()
    {
        if (_configuration is null) return;
        bool light = _configuration.Theme switch
        {
            SystemBackdropTheme.Light => true,
            SystemBackdropTheme.Dark => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Light,
        };
        if (_acrylic is not null) TransparencyMaterial.Tune(_acrylic, Amount, light, Type);
        if (_mica is not null) TransparencyMaterial.Tune(_mica, Amount, light, Type);
    }
}
