using System.Runtime.InteropServices;
using SimpleRcon.Web;

namespace SimpleRcon.Tests;

public partial class PickerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_window_opens_and_can_be_cancelled(bool folder)
    {
        if (!OperatingSystem.IsWindows()) return;
        var title = $"Simple RCON test {Guid.NewGuid():N}"[..28];
        var choosing = Picker.ChooseAsync(folder, title, Path.GetTempPath(), folder ? null : ("Java", "java.exe"));

        nint window = 0;
        for (var i = 0; i < 150 && window == 0; i++)
        {
            await Task.Delay(100);
            window = FindWindowW(null, title);
        }
        Assert.True(window != 0, "The window did not appear.");
        Assert.Contains("already open", (await Assert.ThrowsAsync<UserError>(() => Picker.ChooseAsync(true, "second", null))).Message);

        PostMessageW(window, 0x0010, 0, 0); // Close it, as if Cancel was pressed.
        Assert.Null(await choosing.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string? className, string title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint w, nint l);
}
