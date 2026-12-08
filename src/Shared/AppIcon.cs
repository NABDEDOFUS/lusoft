using System.Drawing;
using System.Windows.Forms;

namespace DofusTurnFocus;

/// Icône LuSoft (lusoft.ico intégré à l'exe). Repli sur l'icône Windows si absente.
public static class AppIcon
{
    public static Icon Get(bool small = false)
    {
        try
        {
            using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("lusoft.ico");
            if (s != null) return small ? new Icon(s, SystemInformation.SmallIconSize) : new Icon(s);
        }
        catch { }
        return SystemIcons.Application;
    }
}
