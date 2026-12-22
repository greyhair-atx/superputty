# Upgrading SuperPuTTY Community Edition

[Back to the manual](README.md) · [Installation and recovery](installation.md)

## Choose the upgrade path

- **Inno setup (introduced in 1.8.4).** Run the newer signed setup in the same installation scope.
- **Older MSI installation.** Back up your files, explicitly remove the installed MSI, then run the signed Inno setup in the original scope.
- **Portable ZIP.** Close SuperPuTTY and extract the new ZIP to a fresh folder. See [portable ZIP instructions](installation.md#no-install-zip).

Before upgrading, back up the active preferences and the entire configured settings folder. See the [manual backup instructions](settings.md#manual-backups-and-preference-recovery) for the files to copy. If your current copy offers **File > Back Up Workspace**, you can also create an archive for [in-app restore or merge](settings.md#backups). Back up external files separately.

## MSI-to-Inno migration

Close SuperPuTTY and its connection clients. Retain a verified recovery MSI matching the installed version and scope. Follow [the MSI removal steps](installation.md#back-up-and-migrate-from-msi) using the actual installed ProductCode. After confirming removal, run the newer signed Inno setup in the original scope.

Removal and installation are separate operations. If replacement fails, preserve logs and backups and restore the matching verified MSI if needed.

## Inno-to-Inno upgrades

Use the same signed EXE for either scope, selecting `/CURRENTUSER` or `/ALLUSERS`. Current-user roots are `%LOCALAPPDATA%\Programs\SuperPuTTY Community Edition`; machine roots are `%ProgramFiles%\SuperPuTTY Community Edition`, differing from historical MSI paths.

Install a strictly newer version in the same scope. Immutable `versions/<version>` directories retain the previous payload while registration and shortcuts activate. Same-version reinstall, downgrade, running/locked files, conflicting MSI registration and unsafe recovery data are rejected. Scope changes require deliberate uninstall/install after backups. Avoid concurrent installations sharing a profile.

After interruption, close setup and retry the **same installer and scope**. Preserve logs and `.upgrade-recovery`; do not edit/delete recovery data or registration. Missing, corrupt or locked backups require investigation. Recovery protects Inno activation, not earlier independent MSI removal. The 1.8.4 upgrade and recovery tests passed in both scopes; see the [validation record](../releases/1.8.4-VALIDATION-20261108.md).

## Settings and compatibility

`%USERPROFILE%\SuperPuTTY.settings` takes precedence over preferences beside `SuperPutty.exe`. Sessions and layouts use the configured settings folder. SuperPuTTY keeps a `.bak` copy of the previous preference save and can recover it when the preference file is missing or damaged. See [preference recovery](settings.md#manual-backups-and-preference-recovery). Keep private backups until you have verified launch, sessions, and layouts.

The ZIP does not migrate registrations or isolate settings. Extract into a fresh directory and deliberately select existing settings. Coexistence with upstream remains unsupported because settings and shortcuts can overlap.

## Historical MSI behavior

CE 1.7.6–1.8.3 used distinct current-user and machine MSI identities. Current-user installs used `%LOCALAPPDATA%\Apps\SuperPuTTY`; machine installs used native Program Files in `SuperPuTTY`. Current-user automatic upgrades exhibited catalog matching and failed-upgrade recovery problems; use explicit removal instead of treating these identities as a safety guarantee.

The historical UpgradeCode was shared with upstream. Legacy MSI bridging covered known community versions **1.6.0 through 1.7.5 inclusive**. MSI ignores the fourth version field, so upstream 1.5.0.0 and community 1.5.0.1 cannot safely be distinguished: remove ambiguous products manually after backups. Do not expand that bridge or use UpgradeCode as an uninstall identifier. See [branding and compatibility](../branding.md) for historical identities.
