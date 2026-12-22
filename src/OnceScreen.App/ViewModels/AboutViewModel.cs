// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OnceScreen.App.ViewModels;

public sealed partial class AboutViewModel : ObservableObject
{
    public static string WebsiteUrl => "https://oh.murr.li/";
    public static string GitHubUrl => "https://github.com/vtstv";
    public static string AuthorName => "Murr";
    public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    [RelayCommand]
    private static void OpenWebsite()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = WebsiteUrl,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private static void OpenGitHub()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = GitHubUrl,
            UseShellExecute = true
        });
    }
}
