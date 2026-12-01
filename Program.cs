using System.Windows;

namespace UsageRings;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        using var mutex = new Mutex(true, "UsageRings.SingleInstance", out bool isNew);
        if (!isNew) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new WidgetWindow();
        app.Run(window);
    }
}
