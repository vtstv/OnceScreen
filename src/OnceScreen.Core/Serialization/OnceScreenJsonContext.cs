// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

using System.Text.Json.Serialization;
using OnceScreen.Core.Models;

namespace OnceScreen.Core.Serialization;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(BackupEntry))]
[JsonSerializable(typeof(GitHubReleaseDto))]
public partial class OnceScreenJsonContext : JsonSerializerContext;
