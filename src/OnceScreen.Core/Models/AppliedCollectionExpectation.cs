// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

/// <summary>A local expectation for a specific installation and previously applied default screen.</summary>
public sealed record AppliedCollectionExpectation(string Folder, Guid PackId, string FileName, string Sha256);

/// <summary>Observed difference from an expectation; never a proof that a game update caused it.</summary>
public sealed record AppliedCollectionDifference(AppliedCollectionExpectation Expectation, BatchScreenState State);
