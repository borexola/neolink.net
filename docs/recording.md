# Recording

The full recording reference: every `"recording": { ... }` option, tiered
storage, capacity monitoring, and footage encryption. For the short version,
see [Recording in the configuration reference](configuration.md#recording-recording---).

> 💾 **Slow disks are handled**: all recording I/O runs on dedicated
> low-priority writer threads behind a bounded memory budget, so an HDD that
> stalls (cache flushes, spin-ups, network shares) can never lag the service or
> the live streams. If the disk falls behind, *recorded* frames are dropped
> (with a log warning) and recording resumes at the next keyframe.

Two recording modes, both switchable **per camera at runtime** from the web UI
(camera ⚙ → RECORDING): the switches persist in `settings.json` next to your
config file (in Docker: the `/config` mount), so they survive restarts:

- **Detection events**: the camera's own motion/AI detections (person, vehicle,
  animal, pushed over the Baichuan connection, no polling and no server-side ML)
  become labeled events with video clips and thumbnails. New events appear in a
  review strip at the top of the web UI; click to play, ✕ to dismiss. The 🕘
  Events button opens the full history grouped by day. Per camera you can also
  pick **which detection types to record** (🧍 person, 🚗 vehicle, 🐾 animal,
  📦 package, 😢 crying, 👁 motion): detections of disabled types are discarded
  entirely. Crying is the audio detection indoor cams offer (E1 series and
  friends): the camera hears crying through its mic and pushes it like any
  other smart detection.
  ⚠ The camera does the detecting: person/vehicle/animal labels only arrive when
  the matching Smart Detection is enabled **in the Reolink app** (camera →
  Settings → Detection). The chips are a Neolink.NET-side filter on what arrives;
  the camera's own settings are never changed.
- **Continuous (24/7)**: classic NVR-style recording into rolling
  `segment_minutes`-long MP4 files, browsable under 🕘 → Recordings (grouped by
  day, click to play). Off by default; enable per camera in the UI.

## Instant timeline scrubbing

Only administrators can change the global **Instant timeline scrubbing** switch in
**Server settings → Recording**. It takes effect without restarting the server.
While on, it indexes sub-stream keyframes as continuous or passive wake footage is recorded.
Older footage without a scrub index may have no drag preview; clicking or releasing the
Timeline slider still seeks normally, and playback still works. Scrubbing does not turn
recording on or wake a camera. Turning it off leaves existing indexes under the normal
retention policy. Refresh an already-open Timeline to pick up the switch.

New installs using the generated starter, Home Assistant add-on, or current bundled example
config default to on when no prior state or footage is found. Upgrades and unmarked manual
configs default to off, even if a camera previously had it enabled. For a genuinely new manual
config, use `bootstrap_instant_timeline_scrubbing` as shown in the example. The first decision
and later changes are saved in `instant-timeline-scrubbing.json` in `ui.state_dir` (the config
directory by default); the bootstrap flag cannot override that file. If the state directory
cannot save the first decision, scrubbing stays off until a setting can be saved.

## Options

| Option | Default | Description |
|---|---|---|
| `path` | *required* | Storage directory; a relative path is taken from the config file's folder (an older install's footage next to the working directory stays in use until moved). In Docker, mount a volume here (e.g. `./recordings:/recordings`) |
| `clips_path` | = `path` | Optional fast tier: new event clips are written here (point it at an SSD for snappy event playback); continuous footage stays on `path` |
| `archive_path` | *unset* | Optional cold tier: enables per-camera archiving, aged footage is **moved** here instead of deleted. Use a different (bigger/slower) drive; in Docker, map a second volume (e.g. `-v /mnt/bigdisk:/archive`) |
| `retention_days` | `7` | Events older than this are deleted (`0` = keep forever) |
| `pre_seconds` | `5` | Video included from before the detection (pre-roll) |
| `post_seconds` | `8` | Quiet time after the last detection before the event closes |
| `max_clip_seconds` | `120` | Hard cap per event; continued activity starts a new event |
| `stream` | `auto` | Stream to record: `auto` (main if served), `mainStream`, `subStream` |
| `segment_minutes` | `10` | Continuous recording: time limit for one segment file (a new file also starts at midnight) |
| `max_segment_size_mb` | `256` | Continuous recording: size limit for one segment file, a new file starts at the next keyframe once the segment reaches this size *or* `segment_minutes`, whichever comes first (keeps high-bitrate streams from producing huge files) |
| `continuous_retention_days` | = `retention_days` | Days to keep continuous footage (`0` = forever) |
| `delete_oldest_when_full` | `false` | When a recording disk runs low (under 2% free, between 2 and 20 GB), the oldest day of footage goes first, 24/7 segments before event clips, across all cameras, until there is room again, so recording never stops. Cameras with the Archive switch on have theirs moved to the archive instead, while the archive is a separate drive with room; the archive itself is never rolled. Retention by age still applies; with retention `0` (forever) this keeps footage for as long as the disk allows |
| `disk_limit_percent` | unset | With `delete_oldest_when_full` on: start freeing the oldest footage once the recordings volume is this full (50 to 99, for example `85`), instead of only when it is nearly full. It counts every file on that volume, not just footage. It applies to the main recordings volume only (never the archive or a separate clips drive), and the limit itself never frees today's or yesterday's footage (the near-full rule above still can). Set retention to `0` to let the limit alone decide how much is kept. In the web UI, saving a limit that would delete footage at the next restart asks you to confirm and estimates how much. Turning it on, or lowering it, on a disk that is already fuller frees the whole excess at the next pass, which can be a lot of footage. At 99 on drives up to about 2 TB (98 up to about 1 TB) it acts no earlier than the near-full rule. On a volume with snapshots the freed space may not come back; the limit then pauses, for longer each time, so it is not a good fit there |
| `encrypt` | `false` | Encrypt new footage at rest (AES-256-GCM): see [Encrypting footage](#encrypting-footage) |

Everything is fragmented MP4 (H.264/H.265 passthrough, video-only) playable in
the browser and by ffmpeg/VLC. Storage layout is plain files, with everything
for one camera-day under a single date folder,
`recordings/<camera>/<date>/detections/<time>-<id>/{event.json, clip.mp4, thumb.jpg, preview.mp4}`
for events and `recordings/<camera>/<date>/continuous/<HH-mm-ss>.mp4` for 24/7
footage, so backups and external tooling are trivial. Recordings from older
versions (events directly under the date folder, continuous under
`<camera>/continuous/<date>`) are migrated to this layout automatically on
startup: directory renames, instant regardless of footage size. Set
`"record": false` on a camera to start with events off (the UI switch can
re-enable it).

## Tiered storage (optional)

Everything works with the single `path` folder: the tiers below are strictly
opt-in and existing setups keep behaving exactly as before:

- **Fast clips tier** (`clips_path`): point it at an SSD and new event clips
  land there for instant review scrubbing, while bulky 24/7 footage stays on
  the big disk.
- **Archive tier** (`archive_path`): once set, each camera's ⚙ → RECORDING
  section gains **Archive event clips** and **Archive continuous footage**
  switches. Retention stays the single clock: when footage reaches the end of
  its retention window, an enabled type is **moved** to the archive instead of
  deleted (e.g. "Keep event clips: 30" moves clips to the archive on day 30).
  One extra knob sets how long the archive keeps footage (blank = forever).
  The events list and the timeline read archived footage transparently. Use a
  different drive for the archive, in Docker, map a second volume
  (e.g. `-v /mnt/bigdisk:/archive` with `"archive_path": "/archive"`;
  `docker-compose.yml` ships commented examples for both tiers). On the Home
  Assistant add-on no extra mapping is needed: point `archive_path` at a
  folder under `/share` or `/media`, NAS shares added in HA under
  Settings → System → Storage appear there automatically.
  While an archive pass moves footage, admins see it live: a
  **background-process strip** in the live view's sidebar (under the storage
  banners) shows what is being archived, camera, day, bytes moved, with a
  progress bar and percentage, and disappears when the pass finishes. The same
  strip is the home for any future long-running server work admins should know
  about (`GET /api/background` serves it; admin-only once accounts exist).

Capacity is watched for you: when any configured location climbs past **90%
used**, the web UI shows an amber warning banner; if one actually runs out of
space, recording to it halts cleanly (no partial files) with a **red** banner
until space is freed: recording resumes automatically. With
`delete_oldest_when_full` on (Server settings → Recording), it never gets that
far: once a disk is under 2% free (between 2 and 20 GB), the oldest day of
footage makes room, 24/7 segments before event clips, across all cameras, or a
move to the archive for cameras with the Archive switch on, while the archive
has room, and the amber banner stays off for that disk, since nearly full is
then its normal state. With `disk_limit_percent` set, it starts earlier, once
the recordings volume is that full; the DISK FREE card then shows the limit,
and says so when it is paused or can't be met. The archive is never rolled:
when it fills, footage is deleted from the recording disk instead, and its own
banner still warns. When split storage is configured, the 📈 Monitor page
grows a STORAGE section showing every
location's free space live.

The Monitor also **forecasts when each disk fills**: free space is sampled
every 15 minutes (persisted across restarts, up to a week of trend), and the
DISK FREE card and each storage card show *"fills in ~23 days at the current
rate"*. The projection is the **net** trend, not the raw write rate, so once
retention starts deleting as fast as the cameras record, it honestly says
*"not filling at the current rate"* instead of inventing a fill date. A fresh
install says nothing for the first ~6 hours while it gathers data
(`GET /api/storage` carries the same numbers: `forecastState`/`forecastDays`).

The Monitor's **FOOTAGE BY CAMERA** section shows how many days each camera
has on disk since its oldest day, with a bar each for 24/7 footage and events;
the lighter part is archived days. Hover a card for each part's oldest day. Users limited to some cameras see only theirs
(`GET /api/storage/cameras`, refreshed every few minutes).

## Encrypting footage

Opt-in encryption at rest for everything the server records: turn on
**Server settings → Recording → Encrypt footage** (or set
`"recording": { "encrypt": true }`) and restart. From then on new event clips,
ambient previews, thumbnails and 24/7 segments are written as chunked
**AES-256-GCM**: a stolen disk, a NAS share mounted elsewhere, or a copied
backup exposes nothing, and any in-place tampering is detected on read.

- **Playback is unaffected.** Files decrypt transparently when served: live
  timeline scrubbing, seeking (HTTP range requests decrypt only the chunks a
  seek touches), event previews and downloads/exports all behave exactly as
  before. AES-GCM is hardware-accelerated, so the cost is a fraction of a
  percent of one core even at main-stream bitrates.
- **Old footage keeps playing.** The format is sniffed per file: plaintext
  recordings from before the switch (or after turning it back off) are served
  raw forever, side by side with encrypted ones. Nothing is re-encrypted or
  migrated. Footage recorded while encryption was ON also keeps playing after
  turning it OFF: the key stays available either way.
- **The key** is derived from the server secret: the `NEOLINK_SECRET_KEY`
  environment variable (32 bytes, base64/hex, the recommended way: the key
  then never touches the footage disk) or the auto-generated `secret.key` in
  the state dir. **Back it up**: without it, encrypted footage is
  unrecoverable, by design. If `secret.key` lives on the same disk as the
  recordings, a thief gets both: prefer the env var, or keep the state dir on
  the OS disk.
- **What it does not do:** event metadata (`event.json`, labels and
  timestamps, no imagery) stays plaintext so the index stays cheap; exports
  are decrypted downloads by definition; and like any at-rest encryption it
  cannot protect against an attacker with full access to the *running* host.
  If you control the machine, full-disk encryption (LUKS, BitLocker, ZFS)
  gives the same guarantee for the whole system: this feature is for setups
  where you can't control the volume (e.g. the HA add-on on an existing disk).

> ⚠ **Docker: map a volume for every configured tier.** Missing directories
> are created at startup so recording never blocks, but if a configured
> container path has no volume behind it, that directory lands in the
> container's writable layer: footage records fine yet lives inside the
> container (gone on `docker rm`) and fills the Docker host's disk. If the
> Monitor's STORAGE section shows a tier with the same capacity as the root
> disk, that's the sign.
