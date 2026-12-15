# Release Notes \u2014 Version 4.2.0

## Special Thanks

Thank you so much @madcowzz for this great work \u2014 this release is made of
his two merged pull requests. Really appreciate all the effort!

## Direct IGG Login (#1) \u2014 by @madcowzz

- Full IGG login with email and password.
- Cookies are preserved per account, and the email is remembered and
  prefilled for subsequent logins.
- The account ID chosen during login is automatically selected.
- Works with existing account captures.
- WebView2 bootstrap and Server 2022 support; the app now prompts to
  install Microsoft Edge WebView2 Runtime when it is missing.
- GPC session data persists through restart.
- Crash diagnostics are only produced with `--crash-log`.
- Avalonia test dependencies aligned to Avalonia 12 and
  SkiaSharp 3.119.3-preview.1.1.

## Account Workspace and Settings (#2) \u2014 by @madcowzz

- Account groups and an alliance sidebar, with group/alliance filtering
  and a stable sidebar selection; switching a filter automatically
  selects the visible accounts.
- Efficient observable workspace collections for account organization.
- Account-specific settings now live in a dedicated gear dialog:
  custom account names, custom server host, and enable/disable controls.
- Persistent per-account settings that survive restart: Help Speed,
  Bounty, Refinery, AutoFarm plans and enabled state, custom account
  name, account group, and custom server host.
- Bulk Enable/Disable actions for the selected accounts only.
- Simplified account card toolbar; fleet-wide controls (rewards
  collection and alliance technology) remain global.
- Direct Login remains visible in the account and empty-state UI.

Thanks again, @madcowzz!
