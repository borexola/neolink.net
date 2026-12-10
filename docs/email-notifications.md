# Email notifications

For the things you want to hear about even when you're not looking at a
dashboard, Neolink.NET can email **critical alerts**. It's off until you opt in:
open ⚙ **Server settings → Notifications**, turn it on, enter one recipient
address and your SMTP details, and **Send test email** to confirm. Settings
apply immediately (no restart) and are stored separately from `config.json`.

All alerts default on once enabled; disable any you don't want. Each is
**edge-triggered and de-duplicated**: you get one email when a condition starts
(re-reminded at most every 6 hours while it persists) and a short "resolved"
follow-up when it clears:

| Alert | Fires when |
|---|---|
| Storage full / recovered | A recording drive runs out of space and recording halts; then when space is freed |
| Server overload | CPU stays near maximum for several minutes |
| Camera offline / back online | A camera is unreachable longer than its threshold (default 10 min, **configurable per camera**; 0 = never); then when it reconnects. Battery cameras dozing are not treated as an outage |
| Recording write failures | Footage fails to write to disk: a failing/disconnected drive or a permissions problem (distinct from "full") |

**Isolation:** the notifier runs on its own background task and swallows every
error, so a wrong or unreachable mail server only logs a warning; it can never
affect recording, streaming or MQTT.

**SMTP transport:** STARTTLS (587) and implicit SSL/TLS (465) are both
supported, with `AUTH LOGIN`. Use a provider **app password** where offered
(Gmail, Outlook, etc.) rather than your main account password.

**About the password at rest.** The SMTP password is encrypted with AES-256-GCM;
the key is an owner-only `secret.key` in the state dir, or the
`NEOLINK_SECRET_KEY` environment variable if set (so the key can live only in
the environment). It is write-only in the UI and never returned by the API.
Be aware of the inherent limit: to send email the app must be able to recover
the password, so this protects it against casual disk/backup exposure but **not**
against someone who already has full read access to the server's files (they'd
have both the key and the ciphertext). That trade-off is unavoidable for any
self-hosted app that sends its own authenticated email.

## Which events notify: the detection-type filter (per camera)

By default every recorded event notifies (email and webhook together) — and an
event can change its mind mid-flight: it often opens as plain motion and only
seconds later is the camera sure of what it saw. The **Notify on these
detection types** rows under Notifications are **per camera**, laid out like
the browser alert rows: each camera gets a row of type chips plus an **All**
button and an **offline** mini-chip. The rows are **default-allow** — every
type notifies unless you switch it off, and a camera with no row at all
behaves exactly as before. An event then notifies **at most once, at the first
moment one of its labels is on for that camera**:

- **The upgrade case works.** An event that starts as motion and is
  reclassified loitering mid-flight notifies the moment the classification
  lands — even with motion off for that camera. It does not wait for the event
  to end, and it does not send twice (once per matching moment).
- **Only fully-muted events are filtered out.** A *person* + *loitering*
  event still notifies when only loitering is off — a type vetoes the event
  only when every one of its labels is off for that camera.
- **The offline chip gates the offline alerts.** The per-row **offline** chip
  arms or mutes that camera's "camera dropped / came back online" notices; the
  global switch and the per-camera threshold above it still gate everything.
- **All flips the row.** *All* turns every type on for the camera, or (when
  they are all on) every one off — same behavior as the browser alert rows.

The filter shapes **notifications only**: recording, the events page and MQTT
are untouched, each camera's own per-type opt-in still applies as before, and
with a delay set (*Send after*) a matching start still waits it out. AI
descriptions follow the same rule — an event that no row allows is never sent
to the model, so it costs no tokens. One deliberate tightening that applies
even with every type on: an event now notifies at most once — a long event
that used to re-notify on close (after the cooldown had passed) gets its one
notification up front instead.

If you tested an early build of this feature with the flat type list, startup
migrates it: the list becomes each camera's mute list, so an existing install
notifies exactly as it did — now expressed per camera.

## Animated preview on event webhooks

Detection events can go to a webhook as well as to email (ntfy, Discord, Gotify,
Slack or your own endpoint), set up on the same page. A snapshot shows one
moment, and for a person who walked past before the camera reported them, that
moment is an empty scene. Switch on **Animated preview in the payload (GIF)** in
the webhook settings and the webhook carries the event as a short moving image
instead: up to 40 frames, 480 pixels wide, with the seconds before the detection
included. Off by default.

- **What it shows** depends on *Send after*. With a delay, it covers the
  pre-roll and the event so far. At 0 (send when the event ends) it covers the
  whole event, and on a camera with **Fetch the camera's own copy of each event**
  switched on it shows that copy, which starts before Neolink's own recording
  did. The notification then waits up to 90 seconds for the copy to arrive.
- **Which presets carry it:** ntfy (as the image), Discord (as the first file)
  and JSON (as `animation`, base64, with `animationType`; `snapshots` is
  unchanged). The Slack and Gotify presets send text only.
- **Size:** a preview over 8 MB is rebuilt smaller, and left out if it is still
  too large; the webhook then goes out with its snapshots as before. It needs
  ffmpeg, which the Docker image includes.

## The moving preview as a URL

A base64 GIF in a webhook payload is what ntfy and Discord want; a phone
notification's image field wants an address it can fetch on its own. When the
**public URL** is set on the same page (the one the link in the payload uses)
and **Hosted animation url (for phone notifications)** is switched on — off by
default, like the inline switch; both on is "both" — the JSON payload also
carries an **`animationUrl`**:

```
https://your-server/media/events/<event id>/animation.gif?t=<ticket>
```

(The `?t=...` part is minted by the server per event when web accounts are
enabled — you never type it yourself; with no accounts the url has no ticket.)

Point the notification's image at that address and it shows the event moving.
The GIF is generated on first view (a few seconds of ffmpeg, from the same
sources and rules as the embedded preview — the camera's own copy when that is
the best footage) and stored next to the clip; later views read that file, so
the phone never pays for the rendering twice. A phone's image fetch arrives a
few seconds after the notification, so the server starts the render in parallel
with the send itself — the fetch lands on work already running or done instead
of waiting out a cold build (a client that times out there gives up without
retrying, and the notification simply shows no image). An event still running
serves a slice up to the fetch; when it ends the cached slice is dropped and
the next view rebuilds from the finished footage. It needs ffmpeg, which the
Docker image includes. A fetch that comes up empty (footage not ready yet,
ffmpeg missing, …) answers 404 with the reason AND leaves a line in the server
log: `event GIF fetch found nothing: …` — the one place to look when a
notification arrives without its picture.

The endpoint lives outside the `/api` prefix the session gate owns — a phone
fetching a notification image holds no Neolink session and cannot carry one.
Instead of an open door, its address is signed: **when web accounts are
enabled**, the `animationUrl` in the payload carries a short-lived ticket as
`?t=...`, minted when the notification goes out (bound to that event's id,
valid for 24 hours). A fetch without a valid ticket — or with one minted for
another event — is refused; with no accounts configured there is nothing to
protect and the route stays open. An event id (camera name, date, time and
four random hex digits) is not secret-grade either: the same footage already
travels inside the very notification that carries the link, as base64 — the
ticket only keeps strangers from browsing event ids they were never sent. If
your reverse proxy enforces its own sign-in on every path, this URL needs a
public exception there too: the ticket authenticates to Neolink, not to your
proxy. In Pangolin that is one rule: open the resource for your server, go to the **Rules** tab and add an *allow* (bypass auth) rule with the path match `media/events/*/*` — exactly the four-segment shape of the GIF URL, nothing else opens up. (Pangolin can also take an access token as `?p_token=…`; this release does not append one to the URL, so the bypass rule is the way.)
