# A restricted Jellyfin user per Member, not a server-to-server protocol

Each **Member** creates an ordinary, restricted Jellyfin user on their **Home server** for every other **Member**: a **Circle account**. The viewer's **Home server** uses that account to read the owner's **Catalog** and to stream. Jellyfin's own user rules then do the enforcement: which libraries are visible, the bitrate cap with the owner's server transcoding above it, and the stream limits. Revoking a Member means disabling their account. Only the viewer's side needs our plugin.

We knowingly depart from MSFP here. MSFP has its own signed protocol with pairing and keys, which means a plugin on both sides and two to three times more code for a circle of four people who trust each other. Never use an admin API key instead, because Jellyfin cannot limit what an API key may do.
