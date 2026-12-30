namespace WinTools;

// Keep native font measurement, multi-row layout and hit testing. Owner draw
// only covers captions, so finish the exposed strip and frame after painting.
sealed class ThemedTabs : TabControl
{
    protected override void WndProc(ref Message message)
    {
        const int Paint = 0xF, Print = 0x317, PrintClient = 0x318;
        base.WndProc(ref message);
        if (message.Msg is not (Paint or Print or PrintClient) || !IsHandleCreated || Disposing) return;
        using var graphics = message.WParam == 0 ? CreateGraphics() : Graphics.FromHdc(message.WParam);
        using var exposed = new Region(ClientRectangle);
        if (SelectedTab != null) exposed.Exclude(DisplayRectangle);
        for (int i = 0; i < TabCount; i++) exposed.Exclude(GetTabRect(i));
        var dark = NativeUi.ActiveTheme?.Dark ?? ThemeColors.IsDark(Parent?.BackColor ?? BackColor);
        using var brush = new SolidBrush(NativeUi.Background(dark));
        graphics.FillRegion(brush, exposed);
    }
}
