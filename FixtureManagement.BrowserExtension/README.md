# Fixture Manager – FullTime & JPL (browser extension)

Fetches the club's FullTime team pages and JPL (Junior Premier League) schedules **in your own browser, when you
click Send**, and sends them to Fixture Manager, which compares them with its fixtures (Review FullTime and Gameweek
pages). It never runs on its own. The JPL publishes its schedules on GotSport (system.gotsport.com).

## Install (Chrome or Edge)

1. Download **FixtureManagerExtension.zip**:
   https://github.com/euanmac/FixtureManagementV3/releases/download/extension/FixtureManagerExtension.zip
2. Unzip it somewhere you'll keep it (e.g. Documents). **Don't delete the folder afterwards** – the browser runs the
   extension from it.
3. Open **`chrome://extensions`** (Edge: **`edge://extensions`**) and turn on **Developer mode**
   (top right in Chrome; left-hand panel in Edge).
4. Click **Load unpacked** and choose the unzipped **FixtureManagerExtension** folder.
5. Pin it: the puzzle-piece icon in the toolbar → pin **Fixture Manager – FullTime & JPL**.

The browser may now and then remind you that a developer-mode extension is on – that's expected.
Work or school computers can block developer-mode extensions; use a personal one if so.

## Use

1. Click the extension's button. Choose the Fixture Manager site (normally **Live**) and sign in with your
   Fixture Manager account. The password isn't stored.
2. Tick the leagues to fetch (your choice is remembered).
3. If any FullTime league is ticked, open any page on **fulltime.thefa.com** in a tab.
4. Click **Send fixtures**. It fetches each team's FullTime page from that tab, a second or so apart. For the JPL it
   uses an open GotSport tab, or opens one in the background (and closes it afterwards). GotSport first checks the
   browser ("Please verify to continue"); this normally passes on its own. If it asks you to do something, the
   extension shows that tab – finish the check there and click Send again. The popup can be closed; reopen it to see
   progress.
5. In Fixture Manager, open **Review FullTime** (or Gameweek) to see and act on the differences.

If FullTime or GotSport refuses a page it stops asking that site and sends what it already has. Fetching some leagues only replaces those
leagues' data; the others are kept.

## Updating

Download the new zip, replace the contents of your FixtureManagerExtension folder with it, then click the reload ↻
button on the extension in `chrome://extensions` (or `edge://extensions`).

## For developers

- Plain JavaScript, no build step: `manifest.json` (Manifest V3), `background.js` (sign-in, fetching, sending),
  `popup.html/js/css`, `icons/`.
- The sites it may talk to are listed in `manifest.json` → `host_permissions`; the popup refuses others.
- Website endpoints: `GET /api/fulltime/plan` (teams to fetch, each with `site` "FullTime" or "JPL" and its
  `pageUrl`), `POST /api/fulltime/upload` (the pages).
- A team is fetched from the JPL schedule when it has both **JPL Team Id** and **JPL Competition Id** (Teams → Edit;
  GotSport's `team` and `event` ids, from a link like `…/org_event/events/59434/schedules?team=4481576`).
- Packaging: the "Package browser extension" GitHub workflow (`.github/workflows/extension.yml`). Bump `version` in
  `manifest.json` for each release.
- Problems: `chrome://extensions` → this extension → **service worker** → Console.
