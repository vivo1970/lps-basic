# Settings through a web form - design

Status: 30 December 2026. Applies to Live Photo Show Basic (Raspberry Pi / Linux, Windows, Android) and
Live Photo Show Send (Android). Pilot: Live Photo Show Send. Done: steps 1 - 2 (Live Photo Show Send) and step 3
(Raspberry Pi / Linux).

## Goals

1. Users change the settings in a **form**, not in a text file: each setting with a fitting control, a short
   explanation and examples of what can be written.
2. A wrong value or two settings that cannot go together are **explained** (what is wrong, why, what can be written)
   and **never saved**.
3. The same form and the same rules on every edition, reachable **from the device itself and from a PC on the
   network**, also for many phones running Live Photo Show Send.
4. The text editor stays as **expert mode**, as today: the whole file, checked with the same rules before saving.

Non-goals: a new file format (the `.ini` stays), a cloud service, accounts.

## Today

| Edition | Settings editing | Checks |
|---|---|---|
| Raspberry Pi / Linux | web page (`webedit.py`, service `lps-basic-web`): text editor, `/api/check`, `/api/save`, Defaults, Export / Import, Delete photos | `config.py` (Python) |
| Windows | web page (`WebSettings.cs`): the same page and API | `Config.cs` (C#) |
| Android (Basic) | text editor in the app (`ConfigActivity`, long press) | `Config.kt` |
| Live Photo Show Send | text editor in the app (`ConfigActivity`, Settings button) | `Config.kt` of Send |

Every parser already refuses a file with errors and names the line. The rules are written by hand four times;
conflicts between settings are scattered in the code; the error text says what is wrong but the user still has to
know the file.

## Architecture

```
            settings schema (JSON, one per product)          shared conformance cases (JSON)
                     |                                                  |
   +-----------------+------------------+                    run by every implementation
   |                 |                  |
 Python            C#                Kotlin
 config.py         Config.cs         Config.kt (Basic, Send)      <- parser = the authority on errors
   |                 |                  |
 HTTP settings server: same API on every edition
   |
 one form page (HTML + JS, generated from the schema) + expert mode (text editor)
   |
 browser on a PC / phone on the network, or a WebView in the Android app
```

### 1. Settings schema - the description of every setting

One JSON file per product (`settings-schema.json`), embedded in each program. It describes; the parser checks.

```json
{
  "product": "lps-send",
  "schema_version": 1,
  "file": "lps-send.ini",
  "sections": [
    {
      "name": "Server",
      "label": "FTP server",
      "help": "The FTP server that receives the photos, usually Live Photo Show Basic.",
      "settings": [
        {
          "key": "address", "type": "host", "default": "192.168.50.1", "level": "basic",
          "label": "Server address",
          "help": "Raspberry Pi: 192.168.50.1. Windows: the address on the start screen of Live Photo Show Basic.",
          "examples": ["192.168.50.1", "192.168.1.20"]
        },
        { "key": "port", "type": "int", "min": 1, "max": 65535, "default": 21, "level": "advanced",
          "label": "Port", "help": "As in [FTP server] port of Live Photo Show Basic." },
        { "key": "password", "type": "password", "default": "camera", "level": "basic",
          "label": "Password", "help": "As in [FTP server] password of Live Photo Show Basic." }
      ]
    }
  ],
  "rules": [ ]
}
```

**Types** (a fixed vocabulary, the same in the three languages):

| Type | Attributes | Control in the form |
|---|---|---|
| `bool` | | switch |
| `int`, `number` | `min`, `max`, `step`, `unit` | number field with the range |
| `choice` | `options: [{value, label, help}]` | drop-down list |
| `multichoice` | `options`, `min_count` | check boxes |
| `ipv4` | `allow_empty`, `empty_means` | address field |
| `host` | IPv4 address or name | text field |
| `port` | | number 1 - 65535 |
| `text` | `max_len`, `pattern`, `pattern_help`, `allow_empty` | text field |
| `password` | `min_len`, `max_len`, `allow_empty` | password field with "show" |
| `path` | `kind`: `folder`, `file`, `relative` | text field |
| `color` | | colour picker and `#RRGGBB` |
| `url` | `schemes` | text field |

**Common attributes:** `default` (or `defaults` per platform: `{"pi": ..., "windows": ...}`), `platforms` (where the
setting exists), `overrides` (attributes that differ on one platform, written over the common ones:
`{"windows": {"help": ..., "options": [...], "default": ...}}`; also on a section, for example its `notes`), `level` (`basic` or `advanced`: advanced settings are folded), `label`, `help`, `examples`, `unit`,
`applies` (`now`, `restart`: what happens after Save), `active_when` (see below). Texts may contain line breaks
(`\n`); the form also starts a new line after every sentence (a full stop followed by a capital, a digit or a
bracket), so that each explanation reads one sentence per line.

**How the form shows a setting** (the value in the file does not change):

| Attribute | Meaning |
|---|---|
| `section` | the section of the file, when the setting is shown in the card of another section (`[Services] ftp_server` with the photos) |
| `widget` | `radio` (buttons, one choice), `select` (a list; another value of the file is shown as `other_label`), `select_other` (a list plus "other", which asks for a value: `other` with `label`, `input_label`), `ftp_location` (`[Source] location` as a folder of this device, or the name / IP address and folder of an external FTP server, by the choice in `mode_field`; labels in `parts`) |
| `slider` | `[min, max]` (and `slider_step`) of a slider next to a number; the field still takes the whole range |
| `form_scale` | the number shown in another unit: `factor`, `unit`, `hint` (`low_space_warning_mb` shown in GB) |
| options `when` | a choice offered only while its condition holds (the channels of the chosen band); `rerender_on` lists the settings that change the choices |
| `empty_is` | the choice an empty value means (`channel =` is `auto`) |
| `adapter_labels` | Wi-Fi adapter names in the list get what they are now ("USB Wi-Fi adapter", "not found now") |

A section may have `active_when` with `inactive_why` (the whole card cannot be changed while the condition does not
hold, with that reason), `notes` (`[{when, text, level}]`: shown in its card while `when` holds; `info` or `warning`),
`label_when` (`[{when, label, help}]`: another title and explanation while `when` holds) and `show_adapters` (the
Wi-Fi adapters found now, from `/api/info` `wifi_adapters`, Raspberry Pi only). Conditions may also count those
adapters: `{"wifi_adapters": [min, max]}`, `{"usb_adapters": [min, max]}` (false where the device does not list them).

All texts are in English, like the program.

### 2. Rules between settings

Conflicts are declared in the schema, each with its own message, so that the form can show them next to all the
settings involved:

```json
"rules": [
  { "id": "dhcp-needs-builtin", "level": "error",
    "if":   { "field": "DHCP server.enabled", "is": true },
    "then": { "field": "Services.dhcp_server", "is": "builtin" },
    "message": "The built-in DHCP server is off in [Services]: set dhcp_server = builtin, or turn [DHCP server] off." },
  { "id": "ports-differ", "level": "error", "different": ["FTP server.port", "Web.port"],
    "message": "The FTP server and the settings page cannot use the same port." },
  { "id": "heic-on-pi", "level": "error", "platforms": ["pi"],
    "if": { "field": "Source.extensions", "contains_any": ["heic", "heif", "hif"] },
    "message": "The Raspberry Pi shows JPEG only: set the camera to JPEG and use jpg, jpeg." },
  { "id": "ap-subnet", "level": "error", "check": "ap_subnet_free",
    "fields": ["AccessPoint.address", "Second Wi-Fi.address"],
    "message": "The two Wi-Fi networks need different subnets." }
]
```

- `if` / `then`: when the first condition holds, the second must hold.
- `different`: the listed settings must have different values.
- `check`: a named check written in code (subnets, URLs, folders) for what the vocabulary cannot express; the schema
  still declares its fields and message, so every edition lists the same checks.
- Conditions: `is`, `in`, `not`, `empty`, `not_empty`, `starts_with`, `contains_any`, combined with `all`, `any`, `not`.
- `level`: `error` blocks saving; `warning` is shown, saving is allowed (for example a very short display time).

`active_when` on a setting (same conditions) does not block anything: the form greys the setting out and says why
("Used only when [Services] ftp_server = builtin").

### 3. The parser stays the authority, the schema is kept in agreement by tests

No rewrite of the four parsers at once:

1. **First step:** the schema describes (form, ranges, options, explanations); each parser keeps checking as today,
   but every error becomes **structured**: `{section, key, line, level, code, message}` (today: a line number and a
   text). The form attaches it to its field.
2. **Agreement tests**, generated from the schema and run in each language: the defaults give no error; for each
   `int`/`number` the values `min - 1` and `max + 1` give an error on that key; for each `choice` an invalid value does;
   each rule has a case that triggers it and one that does not.
3. **Shared conformance cases** (`settings-cases.json`): a settings text and the expected errors (`section`, `key`,
   `code`), run by Python, C# and Kotlin: the three editions of Live Photo Show Basic give the same verdict.
4. **Later:** the typed reads of the parsers (`bool`, `int`, `choice` ...) and the `if`/`then`/`different` rules are
   driven by the schema; only the named `check`s stay as code.

**"What you can write"** is built from the schema and added to every error on a field: the range (`1 - 65535`),
the options, the examples. The text of the parser says what is wrong, the schema says what is right.

### 4. The `.ini` file stays

The file on disk does not change: comments, Export / Import, backups, USB editing and expert mode keep working. The
form writes only the changed values into the current text, keeping the comments (`set_value`, as Defaults and the
QR scan already do), then the parser checks the **whole** text before anything is written.

### 5. HTTP API - the same on every edition

| Method and path | Request | Answer |
|---|---|---|
| `GET /api/schema` | | the schema for this platform (settings of other platforms removed) |
| `GET /api/values` | | `{revision, values: {"Server.port": "21", ...}, errors: [...]}` of the file on disk |
| `POST /api/validate` | `{changes: {"Server.port": "70000"}}` | `{errors: [...], warnings: [...]}` of the file with the changes, nothing written |
| `POST /api/save` | `{revision, changes}` | `200 {revision}`; `422 {errors}` nothing written; `409 {revision, values}` the file was changed meanwhile |
| `POST /api/check`, `POST /api/save-text` | `{text}` | expert mode, as today |
| `POST /api/restart` | - | Restart: the program starts again with the saved settings (feature `restart`; on the Raspberry Pi the network stays on) |
| `GET /api/defaults` | | the default values (keeping Wi-Fi name, Wi-Fi password and page password, as today) |
| `GET /api/info` | | `{product, version, platform, device_name}`: which device this is |

Kept as today: `/api/download`, `/api/export`, `/api/exports`, `/api/photos`, `/api/space`, `/api/delete-photos`.

Android and Windows notebooks: `GET /api/battery` (feature `battery`, listed only where there is a battery): `level`, `plugged`, `charging`, `full`, `hot`, `discharging`,
`minutes_left` (null until it can be estimated: at least 2% down over 5 minutes), the levels `page_warning` and
`screen_warning` of `[Battery]`, `low` / `screen_low`, and the texts `state` and `advice` (the same as the blinking box
on the screen, `Battery.kt`). The form shows the line at the top and a message once while `low`.

`revision` is a hash of the file: two people editing the same device cannot overwrite each other without seeing it.

### 6. One form page

A single page (`settings-form.html` with its script), shared by all editions and generated from `/api/schema`:

- sections; the `advanced` settings folded under "More settings";
- the control of each type, with the explanation and the examples below it;
- checks while typing (`/api/validate`, half a second after the last key): the rules live only in the parser, not
  in JavaScript;
- a setting that is not used greyed out with the reason (`active_when`);
- at the top, the list of problems, each a link to its field; a rule shows its message next to all its settings;
- **Save** disabled while there are errors; after Save, what happens (`applies`: now, or the program restarts);
- **Expert mode**: the text editor of today, with the same checks;
- **Defaults**, **Export / Import**, and the device name and version in the title (many phones: which one is this?).
  Export suggests `LPS-Basic_Settings_YYYYMMDD_HHMMSS.ini` (Live Photo Show Send: `LPS-Send_...`) and asks where to
  save it where the browser allows (`showSaveFilePicker`; in the Android apps the system's Save dialog through
  `window.LPSNative.saveFile(name, text)`), otherwise a download. Import checks the file (`/api/check`, which also
  returns its `values`) and shows it in the form when every problem has a field, otherwise in expert mode.

The canonical copy lives in this repository (`linux/lpsbasic/settings-form.html`, packaged with the Pi and embedded by
the Windows build); the extras of Live Photo Show Basic (logo, free space, Export / Import, Delete photos) appear when
`/api/info` lists them in `features`. Live Photo Show Send keeps a copy, checked by
a hash in its build, updated by a script.

### 7. Where the server runs, and who can reach it

| Edition | Server | Reached from |
|---|---|---|
| Raspberry Pi / Linux | `lps-basic-web` (exists) | network; the orange Settings QR code |
| Windows | `WebSettings.cs` (exists) | network and the PC itself |
| Android (Basic) | new small HTTP server (like `FtpServer.kt`) | the phone (WebView) and the network; Settings QR code |
| Live Photo Show Send | new small HTTP server (Kotlin, shared with Android Basic) | the phone (WebView) and the network, for setting up many phones from one PC |

**Security** (the same on every edition):

- password: HTTP Basic authentication (`[Web] password`). Every edition starts with the same page password,
  `livephotoshow` (an empty value means it too, so files written before keep a working page), and the page is on the
  network from the start; the start screen and the form (`default_warning` of the schema, shown under the field while
  the password is still the default) ask to change it. 4 to 64 characters of any kind (accented letters, symbols,
  spaces; outer spaces are written in quotes), no control characters;
- the WebView inside the app uses `127.0.0.1` with a random token made at each start (no password needed there);
- every `POST` needs a custom header (`X-LPS: 1`) and a JSON body: another web site open in the same browser cannot
  send a request (protection against cross-site requests);
- answers only to private addresses (local network, hotspot), never through a router to the Internet;
- the page and the API never go outside the local network; nothing is sent to the developer.

### 8. Many phones from one PC (Live Photo Show Send)

- Each phone shows its settings address and a QR code of it (for example `http://192.168.50.23:8080/`), and has a
  `device_name` (default: the phone model) shown in the title of the page.
- Discovery (step 6): the **Devices** button of the page lists the programs on the network with a link to each page.
  - Request: the UDP datagram `LPS-DISCOVER 1` to port **48080**, sent to the broadcast address of each IPv4
    network of the device (and to 255.255.255.255), twice (the second after a third of the wait, in case one is lost);
    replies are collected for 1.5 seconds.
  - Reply, sent back to the sender: compact UTF-8 JSON, the same bytes in every edition, for example
    `{"lps_discovery":1,"product":"lps-send","name":"Live Photo Show Send","version":"0.3.3","platform":"android","device_name":"Galaxy A50","port":8080}`.
    `port` is the TCP port of the settings page on the network; the link is `http://<address of the reply>:<port>/`.
    Texts are cut at 80 characters.
  - A program answers only while its settings page answers on the network (the page on, the default), only to private, link-local or loopback addresses, at most 10 replies a second. The
    reply holds nothing secret, and each page still asks for its own password. Live Photo Show Basic and Send may
    run on the same phone: both bind port 48080 with address reuse. On Android the app keeps a Wi-Fi multicast lock
    while its page is on the network, because Wi-Fi chips may drop broadcasts to save power.
  - `/api/devices` (GET): `{"devices": [{address, port, url, product, name, version, platform, device_name, self}]}`,
    this device first (`self`), then by name; `features` of `/api/info` lists `devices`.
  - Code: `linux/lpsbasic/discovery.py`, `windows/src/Discovery.cs`, `app/.../Discovery.kt` (the same file in Live
    Photo Show Send); tests: `linux/tests/test_discovery.py`, `windows/tests/DiscoveryTests.cs`, the host checks of
    both Android apps (the same reply bytes, private addresses, rate limit, real sockets on 127.0.0.1).
- **Copy the settings to other devices** (`features` lists `copy`). The Devices list offers it when it finds other
  devices of the same kind: the same `product` and `platform` (Basic on a Pi to other Pis, Basic on Windows to other
  PCs, Basic on Android to other phones, Send to Send). The browser cannot write into the page of another address,
  so the page asks its own device, which relays:
  - `POST /api/copy` `{"targets": ["http://<address>:<port>/", ...], "password": "...", "values": {"Section.key": "text", ...}}`
    (at most 50 targets, each `http://` with a private IPv4 address) answers `{"results": [{url, device_name, status, count, message}]}`.
  - For each target, one after the other (8 seconds at most per request): `GET /api/info` (the same `product` and
    `platform`, else `other`), `GET /api/values`, then `POST /api/save` `{revision, changes}` with only the settings
    that differ and exist there, with Basic authentication (`lps:<password>`, empty = `livephotoshow`) and `X-LPS: 1`.
    The target checks the settings itself, as when its own form saves them; `409` (saved there meanwhile) is tried
    once more.
  - `status`: `copied` (`count` settings), `same`, `password` (wrong page password), `errors` (refused there:
    `message` holds its first error), `other`, `unreachable`, `invalid` (not a local address).
  - The page sends its **saved** values (changes not saved are not copied: it says so), without the settings marked
    `"copy": false` in the schema (on a section or a setting): what each device keeps as its own - its name, where
    its photos come from, its network and hotspot, its screen or window, and this page (on or off, port, password).
    The page password goes only when "Also give them the page password" is ticked. One password is typed for all the
    chosen devices.
  - On Android the request goes over a plain socket: the app's network security rules allow plain `http://` from its
    own HTTP classes only to `127.0.0.1`, and they stay so for everything else.
  - Code: `linux/lpsbasic/copyto.py`, `windows/src/SettingsCopy.cs`, `app/.../SettingsCopy.kt` (the same in Live
    Photo Show Send); tests: `linux/tests/test_copy.py`, `windows/tests/CopyTests.cs`, the host checks of both
    Android apps (two real pages on 127.0.0.1, wrong password, errors there, another kind, nobody there).

## Plan

| Step | Content |
|---|---|
| 1 | Schema format, structured errors, agreement tests - **Live Photo Show Send** (2 sections, 9 settings) |
| 2 | Kotlin HTTP server and API in Live Photo Show Send; the form page; WebView in the app; network access with password; address and QR code on the main screen |
| 3 | Raspberry Pi / Linux: schema of Live Photo Show Basic, structured errors in `config.py`, the new API in `webedit.py`, the form page - **done** (`settings-schema.json`, `settings_schema.py`, `settings-form.html`, `tests/test_settings_schema.py`). The shared conformance cases come with step 4, when a second parser of Live Photo Show Basic joins |
| 4 | Windows: structured problems in `Config.cs` (`Config.Check`, `Problem`), the schema in C# (`SettingsSchema.cs`, the same code as `settings_schema.py`), the new API and the form page in `WebSettings.cs` (the form and the schema are embedded by `build.ps1`), Restart; Windows texts, its built-in DHCP server (Setup B) and its rules through `overrides` and `platforms` - **done**. The agreement tests of the schema run against each parser: `linux/tests/test_settings_schema.py` (Raspberry Pi, Linux) and `windows/tests/SchemaTests.cs` (Windows) |
| 5 | Android (Basic): structured problems in `Config.kt` (`Config.check`, `Problem`), the schema in Kotlin (`SettingsSchema.kt`, the same code as `settings_schema.py`), the server of step 2 (`SettingsHttp.kt`, `SettingsApi.kt`, `SettingsServer.kt`) and the form in a WebView (`SettingsActivity.kt`: Export with the Android Save dialog, Import with the file chooser, Back asks before losing changes); on the network only with a page password (new `[Web]` section, port 8081 because 8080 is Live Photo Show Send), shown on the start screen with a Settings QR code. Android texts, the `Hotspot` section and `screen_orientation` through `overrides` and `platforms`; the form and the schema are copied into the app's assets by Gradle - **done**. The agreement tests run against the Kotlin parser too (`app/src/test/kotlin/local/lpsbasic/poc/LogicChecks.kt`, `scripts/run-host-checks.ps1`) |
| 6 | Discovery and the Devices list (many phones): the protocol of section 8 in every edition and in Live Photo Show Send, `/api/devices`, the Devices button of the form - **done**; then copying the settings to the other devices of the same kind (`POST /api/copy`) - **done** |

Each step keeps expert mode and passes the existing checks; the user guides change at the step of their edition.
