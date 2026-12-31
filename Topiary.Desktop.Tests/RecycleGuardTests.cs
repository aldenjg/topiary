namespace Topiary.Desktop.Tests;

public class RecycleGuardTests
{
    /// <summary>A described machine, so these mean the same thing on any real one.</summary>
    private static readonly ProtectedLocations Pc = new(
        Trees: new[]
        {
            @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData",
            @"C:\Users\sam\AppData\Local\Topiary",
        },
        Folders: new[]
        {
            @"C:\Users", @"C:\Users\sam", @"C:\Users\sam\Documents", @"C:\Users\sam\AppData",
            @"C:\Users\sam\AppData\Local", @"C:\Users\Public", @"D:\Moved\Pictures",
        },
        UsersRoot: @"C:\Users",
        Profile: @"C:\Users\sam");

    [Theory]
    [InlineData(@"C:\Users\sam\Downloads\ubuntu.iso")]
    [InlineData(@"C:\Users\sam\big.zip")]
    [InlineData(@"C:\Users\sam\Documents\old")]
    [InlineData(@"C:\Users\sam\AppData\Local\SomeApp")]
    [InlineData(@"C:\Users\Public\Videos\trip.mp4")]
    [InlineData(@"C:\Games")]
    [InlineData(@"C:\WindowsBackup")] // shares a prefix with C:\Windows and nothing else
    [InlineData(@"D:\Moved\Pictures\2019")]
    [InlineData(@"D:\Windows")] // an old installation on another drive is just files
    public void OrdinaryThings_AreAllowed(string path) =>
        Assert.Null(RecycleGuard.Refuse(path, Pc));

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\System32\drivers")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\ProgramData\Vendor")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\sam")]
    [InlineData(@"C:\Users\sam\Documents")]
    [InlineData(@"C:\Users\sam\AppData\Local")]
    [InlineData(@"C:\Users\sam\AppData\Local\Topiary\WebView2")]
    [InlineData(@"C:\Users\sam\NTUSER.DAT")]
    [InlineData(@"C:\Users\someoneelse\Videos\film.mkv")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"D:\$RECYCLE.BIN\S-1-5-21\$R123.iso")]
    [InlineData(@"D:\System Volume Information")]
    [InlineData(@"D:\Moved")] // holds the Pictures folder
    public void WhatWindowsNeeds_IsRefused(string path) =>
        Assert.NotNull(RecycleGuard.Refuse(path, Pc));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("notes.txt")]
    [InlineData(@"C:notes.txt")]
    [InlineData(@"\Windows")]
    [InlineData(@"C:\a\..\Windows")]
    [InlineData(@"C:\a\notes.")]      // Windows opens "notes"
    [InlineData(@"C:\a\notes.txt ")]
    [InlineData(@"C:\a\notes.txt:stream")]
    [InlineData(@"\\server\share\file")]
    [InlineData(@"\\?\C:\Windows")]
    public void PathsThatAreNotWhatTheySay_AreRefused(string? path)
    {
        Assert.False(RecycleGuard.TryNormalize(path, out _, out var reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void SeparatorsAreTheOnlyThingNormalized()
    {
        Assert.True(RecycleGuard.TryNormalize("C:/Games/old/", out var path, out _));
        Assert.Equal(@"C:\Games\old", path);
    }

    [Fact]
    public void ThisMachine_ProtectsItsOwnWindowsAndProfile()
    {
        var here = ProtectedLocations.ForThisMachine();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var path in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.System),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     profile,
                     profile + @"\Downloads",
                     profile + @"\Desktop",
                     AppContext.BaseDirectory.TrimEnd('\\'),
                 })
            Assert.True(RecycleGuard.Refuse(path, here) is not null, path);

        Assert.Null(RecycleGuard.Refuse(profile + @"\Downloads\setup.exe", here));
    }
}
