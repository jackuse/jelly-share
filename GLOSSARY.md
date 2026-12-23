# Jelly Share

Lets a small group of friends, each running their own Jellyfin server, watch each other's titles from their usual Jellyfin apps, without any media file being copied.

## Language

**Circle**:
The closed group of **Members** who share their **Catalogs** with each other. Sharing inside a Circle is reciprocal.
_Avoid_: Group, federation, network

**Member**:
A person in the **Circle** who runs their own **Home server**.
_Avoid_: Friend (too loose), user, peer (reserved for the server side)

**Home server**:
The Jellyfin server a **Member** owns and that their own apps connect to.
_Avoid_: Local server, my server

**Catalog**:
The set of titles a **Home server** makes visible to the **Circle**.
_Avoid_: Library (a Jellyfin library is only one part of a Catalog), collection

**Remote title**:
A title that appears on a **Member**'s **Home server** while its file lives on another **Member**'s **Home server**. It appears once, however many **Copies** exist in the **Circle**.
_Avoid_: Federated item, shared item, virtual item

**Circle library**:
A library on a **Member**'s **Home server** that holds only **Remote titles**, kept apart from the Member's own libraries. A series in a Circle library can take its episodes from several **Members**.
_Avoid_: Shared library, remote library

**Sync**:
One pass in which a **Home server** reads the other **Members**' **Catalogs** and updates its **Circle libraries**. Titles that carry no TMDB or TVDB identity are skipped.
_Avoid_: Import, scan, federation

**Copy**:
A given title on one **Home server**: one item there, which can hold several files (a 4K and a 1080p file). When several **Copies** exist, the **Member**'s own **Copy** always comes first.
_Avoid_: Source, instance

**Version**:
One file of one **Copy**, offered in the version list of a **Remote title** when the **Circle** holds more than one file of that title. The first entry of the list is not a Version: it lets the **Home server** choose, with fallback; a Version plays its file only.
_Avoid_: Copy (a Copy can hold several Versions), media source (Jellyfin's internal word)

**Excluded library**:
A Jellyfin library that its owner keeps out of their **Catalog**. Every library that is not excluded is shared with the whole **Circle**.
_Avoid_: Private library, hidden library

**Circle account**:
The restricted Jellyfin user a **Member** creates on their **Home server** for another **Member**. The other Member's **Home server** uses it to read the **Catalog** and to stream.
_Avoid_: Peer user, guest account, federation user

**Shared with**:
Said of a friend whose enabled **Circle account** exists on this **Home server**: they can read its **Catalog**.
_Avoid_: Invited, pending

**Connected to**:
Said of a friend whose **Catalog** this **Home server** reads: they are a **Member** here. Joining is complete when both servers are shared with and connected to each other; the steps can happen in any order.
_Avoid_: Added, linked, paired

**Member status**:
How another **Member**'s **Home server** answered at the last **Sync**: **Reachable**, **Offline** or **Revoked**.
_Avoid_: Health, connection state

**Reachable**:
The **Member status** when their **Catalog** was read normally.

**Offline**:
The **Member status** when their **Home server** did not answer, or answered something unreadable. Their titles stay listed from the last **Catalog** read.
_Avoid_: Down, unavailable

**Revoked**:
The **Member status** when their **Home server** refused our **Circle account**. Their titles are removed at once. The Member stays configured, but access only comes back once the Circle account's password is entered again.
_Avoid_: Banned, unauthorized, offline

**Circle bitrate cap**:
The maximum bitrate a **Member** allows for streams leaving their **Home server** towards the **Circle**. Anything above the cap is transcoded by the owner's **Home server**.
_Avoid_: Bandwidth limit, quota
