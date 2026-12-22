// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

/// <summary>A portable named map from stock screen identifiers to prepared images.</summary>
public sealed record CollectionManifest(int FormatVersion, Guid Id, string Name, List<CollectionScreen> Screens);

public sealed record CollectionScreen(string SlotFileName, string Sha256, long SizeBytes);
