// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace OnceScreen.App.Services;

public sealed class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private static readonly string[] SupportedLanguages = ["en", "de", "ru"];

    private readonly ResourceManager _resourceManager = new(
        "OnceScreen.App.Resources.Strings",
        typeof(LocalizationService).Assembly);

    private CultureInfo _currentCulture = CultureInfo.GetCultureInfo("en");

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CurrentLanguageCode => _currentCulture.TwoLetterISOLanguageName;

    public string this[string key]
    {
        get
        {
            var value = _resourceManager.GetString(key, _currentCulture);
            return string.IsNullOrEmpty(value) ? $"[{key}]" : value;
        }
    }

    public string Format(string key, params object[] args)
    {
        var template = this[key];
        return string.Format(_currentCulture, template, args);
    }

    public void InitializeLanguage(string? savedLanguageCode)
    {
        if (!string.IsNullOrWhiteSpace(savedLanguageCode) &&
            SupportedLanguages.Contains(savedLanguageCode, StringComparer.OrdinalIgnoreCase))
        {
            SetLanguage(savedLanguageCode);
            return;
        }

        var systemLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var resolved = SupportedLanguages.Contains(systemLang, StringComparer.OrdinalIgnoreCase)
            ? systemLang
            : "en";

        SetLanguage(resolved);
    }

    public void SetLanguage(string languageCode)
    {
        var normalized = SupportedLanguages.Contains(languageCode, StringComparer.OrdinalIgnoreCase)
            ? languageCode.ToLowerInvariant()
            : "en";

        _currentCulture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentUICulture = _currentCulture;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguageCode)));
    }
}
