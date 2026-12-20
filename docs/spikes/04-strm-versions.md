# Spike 04: can Remote titles offer a choice of version?

Throwaway; the scripts are in `spikes/04-strm-versions/`. Decision gate for offering, next to the automatic choice, one version per owner's file in Jellyfin's version list.

## Setup

- On A (the viewer), next to a Circle title's `.strm`, two more `.strm` files named `<same name> - <label>.strm`, holding the same Play URL.
- Before adding them, the title is marked favourite with a resume position.
- Done for a movie (in its own folder) and for an episode (in `Season 01`), then the files are removed.

## Results (2026-12-20, Jellyfin 12.4)

| Title | Labels | Grouped as versions | Main item kept (same id, favourite, position) |
|---|---|---|---|
| Movie | `bob 1080p`, `carol 2160p` | yes: 3 media sources, named after the label | yes |
| Episode | `bob 1080p`, `carol 2160p` | yes | **no**: Jellyfin made `carol 2160p` the main item ("Demoting old primary") |
| Episode | `bob`, `carol` | yes | yes |
| Episode | `bob 1080p`, `carol 720p` | yes | **no**: `bob 1080p` became the main item; favourite and position lost |
| Episode | `bob 4K`, `carol HD` | yes | yes |

The main `.strm` keeps its name and stays the first media source. Removing the extra files removes the versions and leaves the item as it was.

**Verdict: pass, with one rule.** A label must never hold a resolution such as `1080p`: Jellyfin parses it, and for an episode it then makes that version the main item, so the episode gets a new id and loses its watch state.

## Consequence for the plugin

The Sync writes one `<title> - <member> <4K|Full HD|HD|SD>.strm` per file when a title has more than one file in the Circle. Its Play URL names the Member, the item and the media source, and plays that file only. The title's own `.strm` stays the automatic choice, with fallback.
