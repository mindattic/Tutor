# Break-glass: recovering a locked-out Tutor admin

Use this when the only person who can manage accounts cannot sign in to Tutor. Tutor runs on the owner's own
machines (`run.ps1`, `https://localhost:7200`); there is no hosted site since Azure was decommissioned on
2026-11-26 (MAT-T297). Passwords are stored only as Argon2id hashes with a pepper, so nobody can read a password
back. Every step below replaces a credential instead. Try the steps in order and stop at the first one that works.

Accounts and sign-in live in the `TutorAuth` database on the shared SQL Server on `mindattic-01`, the mesh's
server, reached by its tailnet name (M.ORCH-T3203). Tutor opens it through `ConnectionStrings:TutorAuth`, which
MindAttic Vault supplies from its Databases entry `TutorAuth` (Tutor's switch to that entry is TUT-T322). The
steps below run SQL as Tutor's own login, `app_tutor`, which is `db_owner` in `TutorAuth` and nowhere else:

- Run it from a mesh node that holds the credential: its Vault Databases entry `TutorAuth` (server, database,
  login) and the password sealed for that Windows user in `%APPDATA%\MindAttic\Mesh\db-app-tutor.json`.
  `orchestrator mesh db connect-string TutorAuth` shows the connection with the password masked, to check it.
  The Orchestrator's `docs/MESH_OPERATIONS.md` ("App logins on mindattic-01") explains how the login is made.
- Use SQL Server Management Studio, or `sqlcmd` with the password in the `SQLCMDPASSWORD` environment variable,
  never `-P`. Do not paste the password or a connection string holding it into a ticket, a chat or a file.
- If no node has the credential, provision the login again (`orchestrator db provision tutor --database
  TutorAuth`); that makes a new password and hands it to every mesh node.

## 1. Another admin is available

That admin opens `/users` and resets the password, or re-enables the account. They can also tick
"must change password". Nothing else is needed.

## 2. The admin has the password but lost the authenticator

Sign in, and on the two-factor step (`/mfa`) tick "Use a recovery code instead" and enter one of the
recovery codes saved during setup. Each code works once. Then enrol a new authenticator at
`/account/mfa/setup`.

## 3. Locked out by too many failed attempts

Lockout is a timed backoff, so waiting clears it. To clear it at once, remove the throttle rows. This
removes the backoff for every account and address, so do it only during a recovery:

```sql
DELETE FROM AuthLoginThrottles;
```

## 4. Authenticator and recovery codes are both lost

Turn two-factor off for that one account. The admin then signs in with the password alone. If
`auth.Mfa.RequireForAdmin` is on, the next sign-in sends them to `/account/mfa/setup` to enrol again.

```sql
DECLARE @u uniqueidentifier = (SELECT Id FROM AuthUsers WHERE NormalizedUserName = UPPER('<username>'));
DELETE FROM AuthRecoveryCodes WHERE UserId = @u;
DELETE FROM AuthUserMfa WHERE UserId = @u;
UPDATE AuthUsers SET MfaEnabled = 0, SecurityStamp = LOWER(REPLACE(CONVERT(varchar(36), NEWID()), '-', ''))
WHERE Id = @u;   -- the new stamp ends every existing session for that account
```

## 5. The password is lost and no other admin or reset email is available

"Forgot password?" sends a reset link only when Vault's `Notifications` bucket holds a complete `email`
entry (SMTP host, port, user, password, sender); without it nothing is sent. Then give the account a
temporary password in the legacy format the library still accepts. It is rehashed to Argon2id at the
next sign-in, and the user must choose a new password straight away.

1. On a trusted machine, make a long random temporary password and compute its legacy hash. Do not save
   the password to a file or paste it into a ticket.

   ```powershell
   $temp = Read-Host 'Temporary password'   # 16+ characters, random
   [Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($temp)))
   ```

2. Put the hash on the account and force a password change:

   ```sql
   UPDATE AuthUsers
   SET PasswordHash = '<base64 hash from step 1>', LegacyHashScheme = 'sha256', PasswordPepperKeyId = NULL,
       MustChangePassword = 1, IsActive = 1,
       SecurityStamp = LOWER(REPLACE(CONVERT(varchar(36), NEWID()), '-', ''))
   WHERE NormalizedUserName = UPPER('<username>');
   ```

3. Sign in with the temporary password. The site sends you to `/account/change-password`, where you set
   the real password. Do this at once: until you sign in, the unsalted temporary hash is the weak point.
4. If two-factor is also lost, do step 4 as well.

## 6. Turning the admin two-factor requirement off for a while

If enrolment itself is broken, an operator can turn the requirement off in Tutor's settings: MindAttic Vault's
Tutor tab, setting `auth` > `Mfa` > `RequireForAdmin`. Restart Tutor after the change, and turn the requirement
back on once the admin has enrolled.

## 7. Nothing else works: the empty-table bootstrap

`AuthBootstrapper` seeds an `admin` account with the secret `bootstrap-token` from Vault's `Security` bucket,
but only when the `AuthUsers` table is empty. Emptying the table deletes every account, so use this only on a
fresh database. Put a long random token in that Vault entry, restart Tutor, sign in as `admin` with it, change
the password, then remove the entry from Vault.

## After any break-glass step

- Check the sign-in audit table (`AuthAuditLog`) for the recovery and for anything unexpected before it.
- If the lockout came from an attack, rotate the affected passwords and look at the sign-in rate limits
  in Tutor's settings (Usage limits group).
- Write down what happened and which step was used.
