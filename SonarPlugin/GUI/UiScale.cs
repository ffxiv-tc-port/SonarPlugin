using Dalamud.Bindings.ImGui;

namespace SonarPlugin.GUI
{
    /// <summary>
    /// 寫死的設計像素依目前字級換算：<see cref="Factor"/>＝<c>ImGui.GetFontSize()</c> ÷ Dalamud 出廠字級。
    /// <c>GetFontSize()</c> 已含全域縮放，所以不再乘 GlobalScale；出廠字級時 <see cref="Factor"/>＝GlobalScale。
    /// 只在繪製期間呼叫（量的是當下推入的字型）。
    /// </summary>
    public static class UiScale
    {
        // Dalamud 出廠字級（internal InterfaceManager.DefaultFontSizePx）；不用 UiBuilder.DefaultFontSizePx：那是使用者改過的字級，當分母會抵銷放大。
        private const float FactoryFontSizePx = 12f * 4f / 3f;

        public static float Factor => ImGui.GetFontSize() / FactoryFontSizePx;

        public static float Px(float designPixels) => designPixels * Factor;
    }
}
