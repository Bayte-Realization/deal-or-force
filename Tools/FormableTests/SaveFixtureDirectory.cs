// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

/// <summary>One private test directory. Keep evidence on failure or on explicit request.</summary>
internal sealed class SaveFixtureDirectory : IDisposable
{
    private readonly DirectoryInfo _root;
    private bool _success;

    internal SaveFixtureDirectory(string test)
    {
        _root = Directory.CreateTempSubdirectory($"dof-{test}-");
    }

    internal string Folder => _root.FullName;
    internal void Passed() => _success = true;

    public void Dispose()
    {
        if (!_success || Environment.GetEnvironmentVariable("DOF_KEEP_TEST_FIXTURES") == "1")
        {
            Console.WriteLine("Test fixtures retained: " + Folder);
            return;
        }

        // Only a private child we created, never a path supplied by a caller.
        _root.Refresh();
        if (!_root.Exists) return;
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (_root.Parent?.FullName != parent || (_root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected test folder location: " + Folder);
        _root.Delete(recursive: true);
    }
}
