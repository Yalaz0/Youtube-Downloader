using System.Windows;

namespace FastLoad.App.Services;

public interface IMotionPolicy
{
    bool ReducedMotion { get; }
}

public sealed class WindowsMotionPolicy : IMotionPolicy
{
    public bool ReducedMotion => SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation;
}
