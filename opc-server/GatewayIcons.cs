using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ModbusOpcServer;

internal sealed partial class GatewayForm
{
    private readonly ToolTip commandTips = new();

    private void SetCommandIcons()
    {
        foreach (var entry in new (Button Button, string Glyph, bool IconOnly)[]
        {
            (start, "play", false), (stop, "stop", false), (diagnosticButton, "diagnostics", false),
            (addDevice, "add", false), (removeDevice, "delete", true), (addTable, "add", false),
            (tableOptions, "tools", true), (deviceSettings, "connection", false), (addTag, "add", false),
            (write, "write", false), (moveTag, "move", false), (csvMenu, "exchange", false),
            (findIec, "diagnostics", false),
        })
        {
            var button = entry.Button;
            var label = button.Text.TrimStart('+', ' ');
            button.AccessibleName = label;
            commandTips.SetToolTip(button, label);
            button.Image = DrawCommandIcon(entry.Glyph, button == start ? Color.White : Accent);
            button.ImageAlign = entry.IconOnly ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft;
            button.TextImageRelation = TextImageRelation.ImageBeforeText;
            button.Text = entry.IconOnly ? "" : label;
        }
    }

    private static Bitmap DrawCommandIcon(string glyph, Color color)
    {
        var image = new Bitmap(16, 16);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        void LineAt(int x1, int y1, int x2, int y2) => graphics.DrawLine(pen, x1, y1, x2, y2);
        switch (glyph)
        {
            case "play":
                graphics.FillPolygon(brush, new[] { new Point(4, 2), new Point(14, 8), new Point(4, 14) });
                break;
            case "stop": graphics.FillRectangle(brush, 3, 3, 10, 10); break;
            case "diagnostics":
                graphics.DrawLines(pen, new[] { new Point(1, 9), new Point(4, 9), new Point(6, 4),
                    new Point(9, 12), new Point(11, 7), new Point(15, 7) });
                break;
            case "add": LineAt(3, 8, 13, 8); LineAt(8, 3, 8, 13); break;
            case "delete":
                graphics.DrawLines(pen, new[] { new Point(4, 5), new Point(5, 13), new Point(11, 13), new Point(12, 5) });
                LineAt(3, 4, 13, 4); LineAt(6, 2, 10, 2);
                break;
            case "connection":
                graphics.DrawRectangle(pen, 2, 3, 11, 7);
                LineAt(5, 13, 10, 13); LineAt(7, 10, 7, 13);
                break;
            case "tools":
                LineAt(2, 5, 14, 5); LineAt(2, 11, 14, 11); LineAt(6, 3, 6, 7); LineAt(10, 9, 10, 13);
                break;
            case "write":
                graphics.DrawPolygon(pen, new[] { new Point(3, 11), new Point(11, 3), new Point(13, 5), new Point(5, 13), new Point(3, 13) });
                break;
            case "move":
                LineAt(3, 8, 13, 8); LineAt(9, 4, 13, 8); LineAt(9, 12, 13, 8);
                break;
            case "exchange":
                LineAt(2, 5, 13, 5); LineAt(10, 2, 13, 5); LineAt(2, 11, 13, 11); LineAt(5, 14, 2, 11);
                break;
        }
        return image;
    }
}
