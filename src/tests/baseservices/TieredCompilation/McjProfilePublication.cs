// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;
using TestLibrary;

// The MulticoreJIT profile is written to a temp file and renamed over the previous one.
public static class McjProfilePublication
{
    // MulticoreJIT is off below DOTNET_MultiCoreJitMinNumCpus (default 2) and on platforms
    // without threads (browser, wasi), where ProcessorCount is 1: no profile is read or
    // written and there is nothing to assert.
    public static bool IsMulticoreJitEnabled => Environment.ProcessorCount >= 2;

    // A privileged process can write a read-only file on Unix.
    public static bool IsReadOnlyFileProtected => OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess;

    [ActiveIssue("No crossgen folder under Core_Root", typeof(Utilities), nameof(Utilities.IsNativeAot))]
    [ActiveIssue("No crossgen folder under Core_Root", TestPlatforms.Android)]
    [ConditionalFact(typeof(McjProfilePublication), nameof(IsMulticoreJitEnabled))]
    public static void PublishedProfileLeavesPreviousFileIntact()
    {
        const string ProfileName = "published.mcj";
        string profilePath = Path.Combine(Environment.CurrentDirectory, ProfileName);
        string previousPath = profilePath + ".previous";
        File.Delete(profilePath);
        File.Delete(previousPath);

        ProfileOptimization.SetProfileRoot(Environment.CurrentDirectory);
        ProfileOptimization.StartProfile(ProfileName);
        RecordedByFirstSession();
        ProfileOptimization.StartProfile(null);

        byte[] firstProfile = File.ReadAllBytes(profilePath);

        // A second name for the file that holds the first profile. A profile written in place
        // goes through that file, where a process starting at the same time reads it half-written.
        File.CreateHardLink(previousPath, profilePath);
        try
        {
            ProfileOptimization.StartProfile(ProfileName);
            RecordedBySecondSession();
            ProfileOptimization.StartProfile(null);

            Assert.NotEqual(firstProfile, File.ReadAllBytes(profilePath));
            Assert.Equal(firstProfile, File.ReadAllBytes(previousPath));
            Assert.Empty(TempFiles(ProfileName));
        }
        finally
        {
            File.Delete(previousPath);
        }
    }

    [ActiveIssue("No crossgen folder under Core_Root", typeof(Utilities), nameof(Utilities.IsNativeAot))]
    [ActiveIssue("No crossgen folder under Core_Root", TestPlatforms.Android)]
    [PlatformSpecific(TestPlatforms.AnyUnix)] // The mode of the replaced file is kept on Unix only.
    [ConditionalFact(typeof(McjProfilePublication), nameof(IsMulticoreJitEnabled))]
    public static void PublishedProfileKeepsFileMode()
    {
        const string ProfileName = "mode.mcj";
        // fopen never creates a file with an execute bit: whatever the umask, only a copy of the
        // mode of the replaced profile gives the published one this mode.
        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string profilePath = Path.Combine(Environment.CurrentDirectory, ProfileName);
        File.Delete(profilePath);

        ProfileOptimization.SetProfileRoot(Environment.CurrentDirectory);
        ProfileOptimization.StartProfile(ProfileName);
        RecordedBeforeModeChange();
        ProfileOptimization.StartProfile(null);

        byte[] firstProfile = File.ReadAllBytes(profilePath);
        File.SetUnixFileMode(profilePath, Mode);

        ProfileOptimization.StartProfile(ProfileName);
        RecordedAfterModeChange();
        ProfileOptimization.StartProfile(null);

        Assert.NotEqual(firstProfile, File.ReadAllBytes(profilePath));
        Assert.Equal(Mode, File.GetUnixFileMode(profilePath));
    }

    [ActiveIssue("No crossgen folder under Core_Root", typeof(Utilities), nameof(Utilities.IsNativeAot))]
    [ActiveIssue("No crossgen folder under Core_Root", TestPlatforms.Android)]
    [ConditionalFact(typeof(McjProfilePublication), nameof(IsMulticoreJitEnabled), nameof(IsReadOnlyFileProtected))]
    public static void ReadOnlyProfileIsNotReplaced()
    {
        const string ProfileName = "readonly.mcj";
        string profilePath = Path.Combine(Environment.CurrentDirectory, ProfileName);
        if (File.Exists(profilePath))
        {
            File.SetAttributes(profilePath, FileAttributes.Normal);
            File.Delete(profilePath);
        }

        ProfileOptimization.SetProfileRoot(Environment.CurrentDirectory);
        ProfileOptimization.StartProfile(ProfileName);
        RecordedInReadOnlyProfile();
        ProfileOptimization.StartProfile(null);

        byte[] recorded = File.ReadAllBytes(profilePath);
        File.SetAttributes(profilePath, FileAttributes.ReadOnly);
        try
        {
            ProfileOptimization.StartProfile(ProfileName);
            ProfileOptimization.StartProfile(null);

            Assert.Equal(recorded, File.ReadAllBytes(profilePath));
            Assert.Empty(TempFiles(ProfileName));
        }
        finally
        {
            File.SetAttributes(profilePath, FileAttributes.Normal);
        }
    }

    [ActiveIssue("No crossgen folder under Core_Root", typeof(Utilities), nameof(Utilities.IsNativeAot))]
    [ActiveIssue("No crossgen folder under Core_Root", TestPlatforms.Android)]
    [PlatformSpecific(TestPlatforms.Windows)] // Access control entries are those of Windows.
    [ConditionalFact(typeof(McjProfilePublication), nameof(IsMulticoreJitEnabled))]
    public static void ProfileDeniedWriteIsNotReplaced()
    {
        const string ProfileName = "denywrite.mcj";
        string profilePath = Path.Combine(Environment.CurrentDirectory, ProfileName);
        // Denying writes leaves the right to delete the file.
        File.Delete(profilePath);

        ProfileOptimization.SetProfileRoot(Environment.CurrentDirectory);
        ProfileOptimization.StartProfile(ProfileName);
        RecordedBeforeWriteDenied();
        ProfileOptimization.StartProfile(null);

        byte[] recorded = File.ReadAllBytes(profilePath);

        // MoveFileExW needs only the right to delete the profile, which the directory grants.
        var profile = new FileInfo(profilePath);
        var denyWrite = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Write, AccessControlType.Deny);
        FileSecurity security = profile.GetAccessControl();
        security.AddAccessRule(denyWrite);
        profile.SetAccessControl(security);
        try
        {
            ProfileOptimization.StartProfile(ProfileName);
            RecordedWhileWriteDenied();
            ProfileOptimization.StartProfile(null);

            Assert.Equal(recorded, File.ReadAllBytes(profilePath));
            Assert.Empty(TempFiles(ProfileName));
        }
        finally
        {
            security = profile.GetAccessControl();
            security.RemoveAccessRule(denyWrite);
            profile.SetAccessControl(security);
        }
    }

    [ActiveIssue("No crossgen folder under Core_Root", typeof(Utilities), nameof(Utilities.IsNativeAot))]
    [ActiveIssue("No crossgen folder under Core_Root", TestPlatforms.Android)]
    [PlatformSpecific(TestPlatforms.Windows)] // rename() replaces an open file on Unix.
    [ConditionalFact(typeof(McjProfilePublication), nameof(IsMulticoreJitEnabled))]
    public static void ProfileHeldOpenIsNotReplaced()
    {
        const string ProfileName = "heldopen.mcj";
        string profilePath = Path.Combine(Environment.CurrentDirectory, ProfileName);
        File.Delete(profilePath);

        ProfileOptimization.SetProfileRoot(Environment.CurrentDirectory);
        ProfileOptimization.StartProfile(ProfileName);
        RecordedBeforeProfileHeldOpen();
        ProfileOptimization.StartProfile(null);

        byte[] recorded = File.ReadAllBytes(profilePath);

        // Without FileShare.Delete, MoveFileExW cannot replace the profile while it is open.
        using (new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ProfileOptimization.StartProfile(ProfileName);
            RecordedWhileProfileHeldOpen();
            ProfileOptimization.StartProfile(null);
        }

        Assert.Equal(recorded, File.ReadAllBytes(profilePath));
        Assert.Empty(TempFiles(ProfileName));

        // The next session publishes once the profile is closed.
        ProfileOptimization.StartProfile(ProfileName);
        RecordedAfterProfileReleased();
        ProfileOptimization.StartProfile(null);

        Assert.NotEqual(recorded, File.ReadAllBytes(profilePath));
    }

    // The temp files of this process only: an earlier run that was killed may have left its own.
    private static string[] TempFiles(string profileName) =>
        Directory.GetFiles(Environment.CurrentDirectory, $"{profileName}.{Environment.ProcessId}.*.tmp");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedByFirstSession()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedBySecondSession()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedBeforeModeChange()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedAfterModeChange()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedInReadOnlyProfile()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedBeforeWriteDenied()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedWhileWriteDenied()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedBeforeProfileHeldOpen()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedWhileProfileHeldOpen()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordedAfterProfileReleased()
    {
    }
}
