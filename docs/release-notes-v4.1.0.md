# Release Notes — Version 4.1.0

## GrowUP

- Completed GrowUP city and hero upgrades: buildings upgrade in priority order
  (Castle and prerequisites first) against the server-reported construction
  queue, and heroes are fed Battle Manuals one at a time, waiting for the
  server reply and a positive hero-state update before using the next manual.
- City construction queue slots are now tracked from the server (working,
  idle, temporarily unlocked, locked) instead of being guessed, with a
  persistent per-account local upgrade history.
- GrowUP can now use bag resources to cover a city's resource deficit — only
  with the user's consent (or the session's "use bag resources automatically"
  option), and only when the bag covers the full deficit.

## Auto Farm

- A dispatch whose server outcome is unknown (no create-march reply within
  30 s, or no occupied sighting within 15 minutes) no longer parks its slot
  until a reconnect, and never stops the fleet: the slot is quarantined for
  at most 1 minute while adoption/home/collect evidence is checked, then it
  resumes farming on its own (the server's 5017/5043 rejection ladders guard
  the re-probe). The old fleet-wide stop flag is gone — only a user Stop
  stops a slot now.
- The Auto Farm panel is now purely an army-list editor (heroes, troops,
  vehicles, counts): edits are drafts until **Save** persists the list as
  this account's ready template. The account card shows a modern status
  chip in its place — green **Auto Farm Ready** when a complete list is
  saved, red **Auto Farm Not Ready** when none is, filled while gathering —
  and clicking the chip opens the panel.
- New **Start AutoFarm** toolbar toggle next to Auto Bounty: it starts
  farming on every connected account that has a saved army list, using
  exactly those saved settings, including accounts that connect later.
  Flipping it off stops the running farms. Plans saved by earlier versions
  are migrated automatically to ready templates.

## Refinery

- The per-account Refinery card button was replaced by a single toolbar
  **Auto Refinery** toggle next to Auto Bounty. Turning it on starts the
  Refinery automation (refill, harvest, level up) on every connected
  account that has a Refinery building; the card's modern chip shows green
  for those accounts, red for accounts without the building (left
  completely untouched), and a filled running state while it works.
  Accounts that connect or report their building later start automatically
  while the toggle stays on.
