// -----------------------------------------------------------------------------
// Copyright (c) 2026 Murr (https://github.com/vtstv)
// Licensed under the MIT License. See LICENSE file in the project root.
// -----------------------------------------------------------------------------

namespace OnceScreen.Core.Models;

// 'Original' means a byte-for-byte match to the oldest available local backup,
// not proof that this image was shipped by the game publisher.
public enum SlotModificationState { Unknown, Original, Modified }
public enum GalleryFilter { All, Original, Modified, Pinned, Unknown, OnceScreen }
public enum GallerySort { Newest, Oldest, NameAscending, NameDescending, Largest, Smallest }

public sealed record GallerySlotState(PhotoSlot Slot, bool HasBackup, SlotModificationState Modification);
