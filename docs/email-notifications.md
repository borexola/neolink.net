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

## Animated preview on event webhooks

Detection events can go to a webhook as well as to email (ntfy, Discord, Gotify,
Slack or your own endpoint), set up on the same page. A snapshot shows one
moment, and for a person who walked past before the camera reported them, that
moment is an empty scene. Switch on **Animated preview of the event (GIF)** in
the webhook settings and the webhook carries the event as a short moving image
instead: up to 40 frames, 480 pixels wide, with the seconds before the detection
included. Off by default.

- **What it shows** depends on *Send after*. With a delay, it covers the
  pre-roll and the event so far. At 0 (send when the event ends) it covers the
  whole event, and on a camera with **Fetch the camera's own copy of each event**
  switched on it shows that copy, which starts before Neolink's own recording
  did. The notification then waits up to 90 seconds for the copy to arrive.
- **Which presets carry it:** ntfy (as the image), Discord (as the first file),
  Telegram (as a GIF that plays in the chat) and JSON (as `animation`, base64,
  with `animationType`; `snapshots` is unchanged). The Slack and Gotify presets
  send text only.
- **Size:** a preview over 8 MB is rebuilt smaller, and left out if it is still
  too large; the webhook then goes out with its snapshots as before. It needs
  ffmpeg, which the Docker image includes.
- **As a link:** **Deliver the animated preview** picks *In the message* (the
  default), *As a link*, or *Message and link*. With a link, the GIF is saved
  with the event (encrypted when footage encryption is on, deleted with the
  event) and the JSON body gains `animationUrl`; as a link alone it leaves
  `animation` and `animationType` out. In a custom template or header, write
  `{animationUrl}`. The link needs **Server address for links** and is signed:
  it opens without signing in for 24 hours, for that one event. Without a
  server address the preview stays in the message. In the ntfy shape the body
  is the picture, so the link goes in a header. On a server without web
  accounts the link opens with no ticket, like the event's other media; a
  reverse proxy with its own sign-in still stands in front of it. Links
  already sent keep working after link delivery is switched off, until they
  expire or the event is deleted.

## Notification types per camera

A camera with **Email events** or **Webhook events** on notifies for every event
it records. To narrow that, open the camera's settings and switch types off
under **Notify for**; **All** goes back to everything. The choice applies to
email, webhook and Telegram alike, and changes nothing about what is recorded.

- An event that starts as a type you switched off (motion, say) and then gains
  one you kept (person) is sent then, once, after the usual *Send after* delay.
- A recording you start by hand carries no detection type, so it notifies only
  with **All**.
- Emergency mode sends every event regardless.

## Telegram

The **Telegram** webhook preset sends alerts to a chat through your own bot.

1. In Telegram, send `/newbot` to **@BotFather** and copy the token it gives
   you (`123456:ABC-DEF…`).
2. Under ⚙ **Server settings → Notifications**, turn on **Send webhook
   notifications**, pick **Telegram**, paste the **Bot token** and press
   **Connect**.
3. In Telegram, open the bot (a new bot shows a **Start** button first: press
   it) and send it the message Neolink shows (`/start` and a six-character
   code): the chat ID fills in. Save: the section now reads **Connected to**
   that chat. Then press **Send test webhook**.
4. Switch on **Webhook events** on each camera that should notify you.

- **What arrives:** one message per event: the GIF when the animated preview is
  on, otherwise the snapshots (one photo, or an album of up to ten), with the
  text as the caption.
- **Connect** reads the bot's messages for at most five minutes, until the
  code arrives, and marks what it read as received. A message that comes
  without the code is named on the screen (sender only, never its text) and
  answered once by the bot; ten wrong codes end the attempt.
- **A group or channel:** add the bot to the group and send the group
  message Neolink shows (`/start@yourbot` and the code) there. For a channel,
  make the bot an admin and post the code there.
- **Connect needs the bot to itself.** It cannot run on a bot that has a
  webhook or that another program reads (Home Assistant's Telegram integration
  in polling or webhook mode, for one): give Neolink its own bot, or type the
  chat ID yourself (a number, negative for a group, or `@channelname`).
- **Topic ID** posts into one topic of a group with topics; leave it empty
  otherwise.
- **The bot token** is stored encrypted like the SMTP password and never
  returned by the API.
- **Disconnect** forgets the bot token, chat ID and topic ID, so no new
  Telegram alert goes out until you connect again (to change the chat,
  disconnect and connect again, or edit the Chat ID). The token itself stays
  valid: send `/revoke` to **@BotFather** to replace it.
- The webhook has one target, so Telegram takes the place of ntfy or Discord.

## Phone alerts

Phones with the Neolink.NET app (and, later, browsers) get an alert for each
new event their account may see, by standard Web Push: through ntfy or another
UnifiedPush app, or Google's push service on an ordinary Android phone.

- **Each account turns alerts on for its own devices** (viewers too), up to 10,
  and can limit them to some cameras or event types. Camera limits are checked
  when an alert is sent, and the camera's notification types apply.
- **A burst on one camera** sends one alert at once, then at most one a minute
  that says how many events it stands for.
- **The message holds** the event id, camera, type, start time and server name.
  It is encrypted for the device; no picture, address or token is in it.
- **No alert goes to the makers of Neolink.NET.** Your server sends each one
  straight to the phone's push service. That service sees when a message came
  and from which internet address, but cannot read it.
- **A device goes** when the session that added it ends (sign-out, password
  change, account removed), the push service says it is gone, or attempts keep
  failing for at least a day with no gap longer than 12 hours.
  If `push.json` cannot be written, a removal still stops alerts for that run.
  After a restart, a stale device stays inactive if its session was durably ended.
- **Server settings, Notifications, Phone alerts** switches alerts off for the
  whole server. Push servers on private networks are refused unless **Allow push
  servers on the local network** is on (for a self-hosted ntfy); loopback and
  link-local addresses always are.
