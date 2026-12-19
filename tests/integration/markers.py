"""Writes an intro marker straight into an owner's database. Jellyfin has no API to write markers, and serves only the
markers of an installed provider: they are written under Jelly Share's provider, so the owner needs the plugin
installed (a real owner would have Intro Skipper). The owner drops them again when it refreshes the item."""
import hashlib, os, sqlite3, uuid

INTRO = (10_000_000, 30_000_000)  # 1 s to 3 s

# A provider's id is the MD5 of its lower-case name over UTF-16, read as a .NET Guid.
PROVIDER_ID = uuid.UUID(bytes_le=hashlib.md5("jelly share".encode("utf-16-le")).digest()).hex


def seed_intro(spike, server, item_id):
    """Gives item_id on server ("a", "b" or "c") the INTRO marker; idempotent."""
    db = sqlite3.connect(os.path.join(spike, f"data/{server}/config/data/jellyfin.db"), timeout=30)
    with db:  # Jellyfin stores Guids upper-case
        db.execute("INSERT OR REPLACE INTO MediaSegments (Id, EndTicks, ItemId, SegmentProviderId, StartTicks, Type) VALUES (?, ?, ?, ?, ?, 5)",
                   (str(uuid.uuid5(uuid.NAMESPACE_URL, "jellyshare-test-intro")).upper(), INTRO[1], str(uuid.UUID(item_id)).upper(), PROVIDER_ID, INTRO[0]))
    db.close()
