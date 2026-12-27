using Fettle.Core;
using Xunit;

public sealed class SafetyTests
{
    [Fact] public void An_administrator_ignores_the_users_own_folders_in_the_search_path() =>
        Assert.Equal(@"C:\Windows\system32;C:\Windows;C:\Program Files\Tool", SearchPath.Protected(@"%SystemRoot%\system32;%USERPROFILE%\bin;relative;%windir%;C:\Program Files\Tool", @"C:\Windows", @"C:\Windows\system32"));

    [Fact] public void Nothing_is_saved_through_a_folder_that_points_elsewhere()
    {
        var root = Directory.CreateTempSubdirectory("fettle-link-").FullName; var real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName; var link = Path.Combine(root, "link");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{real}\"") { CreateNoWindow = true })!) p.WaitForExit();
        try
        {
            Assert.True(Directory.Exists(link));
            Assert.Throws<IOException>(() => Files.Replace(Path.Combine(link, "x.json"), "{}")); Assert.Empty(Directory.GetFiles(real));
            Files.Replace(Path.Combine(real, "x.json"), "{}"); Assert.Single(Directory.GetFiles(real));
        }
        finally { Directory.Delete(link); Directory.Delete(root, true); }
    }
}
