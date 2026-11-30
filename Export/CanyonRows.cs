using WfrQud.Core;

namespace WfrQud.Export;

/// <summary>
/// Text rows for a collapsed canyon sample, shared by Studio and the standalone HTML report so both
/// draw the same thing. Air and shell cells keep the host map's characters. Inside the carve, a
/// wall-rim sample draws its floor as '.', its wall rim as 'X' and everything else as '#';
/// otherwise the background is '#' and every other color is '.'.
/// </summary>
public static class CanyonRows
{
    public static string[] Build(byte[] sym, CanyonMask mask, ColorRoles roles)
    {
        var rows = new string[mask.Height];
        var buf = new char[mask.Width];
        for (int y = 0; y < mask.Height; y++)
        {
            for (int x = 0; x < mask.Width; x++)
            {
                int i = y * mask.Width + x;
                if (mask.Cells[i] == MaskCell.Air) buf[x] = mask.OriginalChars[i];
                else if (mask.Cells[i] == MaskCell.Shell) buf[x] = mask.OriginalChars[i] == 'X' ? 'X' : '#';
                else if (roles.WallRim) buf[x] = sym[i] == roles.Floor ? '.' : (sym[i] == roles.Wall ? 'X' : '#');
                else buf[x] = sym[i] == roles.Bg ? '#' : '.';
            }
            rows[y] = new string(buf);
        }
        return rows;
    }
}
