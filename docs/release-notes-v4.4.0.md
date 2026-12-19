# Release Notes — Version 4.4.0

## Auto Connect

A new switch in the ☰ menu: **Auto Connect → ON / OFF**. It is **OFF by
default** and starts off again on every run (it is not saved).

While it is ON, every account is kept online:

- **Any disconnect is undone at once.** It does not matter why an account went
  offline — the server dropped it, the network blinked, it was disconnected by
  hand from the card or with Disconnect All — it is connected again right away.
- **Turning it ON connects the offline accounts** one after another, like
  Connect All, and from then on the backend reconnects each one by itself.
- **The card shows Connecting** during every attempt, and goes back to
  Connected when the login completes.
- **A failed attempt is retried** after 3 seconds, then 6, 12 and 24, and then
  every half minute until it works. The console shows the reason and when the
  next try is.
- **A rejected login waits longer.** When the LoginServer no longer accepts the
  saved session, the next try is 5 minutes later and the console says to log in
  again (Direct Login) or record a new capture.

Turning it OFF returns to the normal behaviour: a disconnected account stays
offline until it is connected again by hand.

### To keep in mind

- With Auto Connect ON an account cannot be kept offline. Turn Auto Connect OFF
  first before replacing an account JSON or logging into an account elsewhere.
- **Auto Disconnect For Next Farm is paused while Auto Connect is ON.** The
  farm's idle disconnect would be undone immediately, so the account simply
  stays online and the farm keeps running. It works again as before once Auto
  Connect is turned off.
- The switch is for the whole account list, not per account.

## Other

- The shared backend understands the new command `auto_connect_set` with
  `"enabled": true/false` and reports the change as an `auto_connect_state`
  event. The CLI help lists it.
