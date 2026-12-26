namespace Flarial.Launcher.Dialogs.Metadata;

sealed class VersionListFailureDialog(string reason) : MessageDialog
{
    protected override string Title => "⚠️ Version List Unavailable";

    protected override string Message => $@"The Minecraft version list couldn't be loaded.

• The service may be temporarily unavailable, wait a moment & try again.
• Check your internet connection.

Details: {reason}

If you need help, join our Discord.";

    protected override string Primary => "Retry";
    protected override string Secondary => "Exit";
}
