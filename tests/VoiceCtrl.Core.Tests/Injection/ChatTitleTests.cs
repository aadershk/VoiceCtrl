using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Paste where I started's "original chat" rule (ticket 28): a chat app's title names the
/// open chat, and an unread counter in it must not read as another chat.</summary>
public class ChatTitleTests
{
    [Theory]
    [InlineData("(3) WhatsApp", "WhatsApp")]
    [InlineData("WhatsApp", "WhatsApp")]
    [InlineData("* general (Channel) - Acme - Slack", "general (Channel) - Acme - Slack")]
    [InlineData("! general (Channel) - Acme - Slack", "general (Channel) - Acme - Slack")]
    [InlineData("(12+) Discord | #general | Server", "Discord | #general | Server")]
    [InlineData("Chat | Mark | Microsoft Teams [2]", "Chat | Mark | Microsoft Teams")]
    public void UnreadCounters_AreNotAnotherChat(string title, string chat) =>
        Assert.Equal(chat, WindowsPasteTargets.ChatTitle(title));

    [Fact]
    public void AnotherChannel_IsAnotherChat() =>
        Assert.NotEqual(
            WindowsPasteTargets.ChatTitle("general (Channel) - Acme - Slack"),
            WindowsPasteTargets.ChatTitle("random (Channel) - Acme - Slack"));
}
