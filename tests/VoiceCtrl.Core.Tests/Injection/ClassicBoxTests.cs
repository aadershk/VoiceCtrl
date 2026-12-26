using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Which focused windows get a second Ctrl+V when the first one missed (4.1 · 47).</summary>
public class ClassicBoxTests
{
    [Theory]
    [InlineData("Edit")]
    [InlineData("RichEdit20W")]
    [InlineData("RICHEDIT50W")]
    [InlineData("RichEditD2DPT")]
    [InlineData("WindowsForms10.EDIT.app.0.1f550a4_r3_ad1")]
    [InlineData("WindowsForms10.RichEdit50W.app.0.1f550a4_r3_ad1")]
    [InlineData("TEdit")]
    public void ClassicBoxes_AreTold(string className) => Assert.True(ClassicBox.IsClassName(className));

    /// <summary>These open the clipboard more than once, or can take their time over Ctrl+V.</summary>
    [Theory]
    [InlineData("Chrome_RenderWidgetHostHWND")]
    [InlineData("_WwG")]
    [InlineData("HwndWrapper[VoiceCtrl;;5c1d]")]
    [InlineData("Windows.UI.Core.CoreWindow")]
    [InlineData("Scintilla")]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS")]
    public void OtherBoxes_AreNot(string className) => Assert.False(ClassicBox.IsClassName(className));
}
