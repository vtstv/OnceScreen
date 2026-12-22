// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

/// <summary>Uncompressed BGRA pixels for a bounded, on-screen preview.</summary>
public sealed record PreviewFrame(byte[] Pixels, int Width, int Height);
