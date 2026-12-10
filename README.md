# RemoteUpdate

RemoteUpdate is a Windows desktop application for managing Windows updates on remote servers. It uses PowerShell Remoting and the [PSWindowsUpdate module](https://www.powershellgallery.com/packages/PSWindowsUpdate), together with a PowerShell virtual-account session configuration, to run updates without creating scheduled jobs.

It is intended for smaller environments where a full update-management solution is not available. Test the application and your update and restart procedures in a lab before using them in production.

<p align="center">
  <img alt="RemoteUpdate in action" src="https://raw.githubusercontent.com/aimaat/RemoteUpdate/master/RemoteUpdate.png">
</p>

## Requirements

- Windows Server 2012 or newer on the remote servers, and Windows PowerShell 5.
- Windows and .NET Framework 4.7.2 on the computer running RemoteUpdate.
- DNS names that resolve to the intended servers. The application is designed for hostnames rather than direct IP addresses.
- PowerShell Remoting / WinRM enabled and reachable on the remote servers, including applicable firewall rules, and credentials with the required administrative permissions.
- ICMP echo allowed if you want to use the reachability indicator. Ping status alone does not establish that PowerShell Remoting is working.
- PSWindowsUpdate installed on each target, or the permissions and network access needed to install its prerequisites. RemoteUpdate checks the connection and can attempt to install the NuGet provider and PSWindowsUpdate and create the configured virtual-account session configuration.
- Write access to the application directory for the default configuration, saved scripts, logs and application updates.

WinRM authentication and TrustedHosts depend on your domain and network configuration. Use the narrowest appropriate trusted-host configuration for your environment.

## Managing servers

1. Enter a server's DNS name in the last empty row and leave the field to create the next row.
2. Set the options and, if needed, use **Credentials** to enter a username and password for that server. When the current Windows identity has the required access, separate credentials are not necessary.
3. Use the arrow beside **Update** to select an action, then click the action button. Use the **X** in a populated row to delete that server.
4. To act on several servers, select **Enabled** for each target and use the action beside **Update All**. The checkboxes in the bottom row set or clear the corresponding option for all rows.
5. Use **Save** to persist the current server list and application settings.

The server list scrolls when necessary; its column headings and bottom controls remain visible while scrolling vertically. The server-name background shows reachability: green means the last ping succeeded, red means it failed, and violet means no IP address was resolved. **Uptime** is retrieved separately over PowerShell Remoting.

### Server options

| Option | Effect |
| --- | --- |
| **AcceptAll** | Accept available updates automatically. If it is disabled, the PowerShell window is enabled for interactive selection. |
| **Drivers** | Include driver updates; otherwise the update command excludes the Drivers category. |
| **Reboot** | Allow a restart after update installation when one is required. Ordered updates handle restarts separately, as described below. |
| **GUI** | Show a PowerShell window rather than run it hidden. Disabling it also enables **AcceptAll**. |
| **Mail** | Request an update report when the SMTP settings are complete. |
| **Enabled** | Include the server in an **All** action. It does not prevent an action started directly on that server. |
| **Order** | Set the server's update/restart group from 0 to 99. This column appears when **Strict Bootorder** is enabled. |

### Actions

- **Update** installs Windows updates with the row's options. **Update All** targets enabled servers.
- **Pending** checks Windows restart indicators and displays whether a restart is pending.
- **Reboot** requests an immediate forced restart; **Reboot All** does the same for enabled servers. This action does not use the ordered-update sequence.
- **Script** opens the script dialog and runs the entered PowerShell script remotely. **Script All** asks for the script once and targets enabled servers with a resolved address. It does not use the ordered-update sequence.

The loading animation indicates an operation in progress; the checkmark indicates successful completion and the error icon indicates failure. Consult the log for details.

## Ordered updates and restarts

Enable **Strict Bootorder** in Settings to show the **Order** column. The ordering applies to **Update All**, not to an individual update, **Reboot All**, or scripts.

- Order **0** is outside the sequence. Its enabled servers run independently, starting alongside the ordered work.
- Positive order values run as groups in ascending numerical order; gaps are allowed. Servers with the same value belong to the same group.
- With **Strict Bootorder** alone, installations can start in parallel across groups. Restarts are handled in group order after the members' installations finish.
- A server is restarted by the sequence only when its **Reboot** option is selected and the pending-restart check reports that a restart is needed. If no restart is pending, the server can complete without one. The next group waits until the preceding group's required restarts have been confirmed by a newer boot time and remote access.
- With **Strict Installorder** also enabled, installation of a positive-order group waits until the preceding positive-order group has completed, including required confirmed restarts. Order 0 remains independent. **Reboot** must be selected for every enabled server with a positive order before this mode can start.

For example, servers with order 1 finish their applicable restarts before order 2 can restart; with **Strict Installorder**, order 2 also waits to begin installation. If an installation, pending check or restart confirmation fails, later ordered groups are not released. Restart confirmation waits approximately 30 minutes; individual remote status reads have a 60-second timeout. Order-0 servers are independent of failures in positive-order groups.

The interface is disabled while an ordered run is active. Duplicate enabled server names, existing server operations, invalid additional update parameters and reboot-related parameters in **PS WU Commands** prevent an ordered run from starting. Do not rely on ordered behaviour for a separately started action.

## Settings

Open **Settings** to configure:

- **SMTP Server Settings**: server, port, sender and recipient for reports. **Send Test** attempts to send a test message and shows success or failure by color. The application does not provide SMTP authentication or TLS settings in this dialog.
- **PS Virtual Account**: name of the PowerShell virtual-account session configuration. The default is `VirtualAccount`.
- **PS WU Commands**: additional arguments appended to the PSWindowsUpdate command, for example `-MicrosoftUpdate` or `-NotTitle OneDrive`.
- **Verbose Logging**: include verbose messages in the log.
- **Strict Bootorder** and **Strict Installorder**: configure the **Update All** sequence described above. Strict Installorder can only be enabled when Strict Bootorder is selected.

**OK** applies settings to the current session; use **Save** in the main window to persist them. **Cancel** discards changes made in the Settings dialog.

## PowerShell scripts

Choose **Script** or **Script All** from an action selector. The dialog accepts multi-line scripts, including nested quotes and here-strings. **OK** checks PowerShell syntax before starting the script; the maximum script length is 32,740 characters. The GUI option controls whether the PowerShell window is visible.

To reuse a script, click **Save** in the script dialog and provide a name. The dropdown lists saved scripts and loads the selected script into the editor; it is disabled when no scripts exist. Saving an existing name asks for confirmation before replacing it. Scripts are stored immediately in `RemoteUpdateScripts.xml` beside the executable, independently of the main window's **Save** button. If that file cannot be read, script saving is disabled to protect it.

## Saving, loading and files

The following files are stored beside the executable:

| File | Purpose |
| --- | --- |
| `RemoteUpdateServer.xml` | Default server list, options, order and saved credentials; loaded at startup. |
| `RemoteUpdateSettings.xml` | Application settings; loaded at startup. |
| `RemoteUpdateScripts.xml` | Named PowerShell scripts. |
| `RemoteUpdateLog-*.txt` | Session log and diagnostic messages. |

**Save** writes the default server and settings files. The **As** button beside it exports only the server list to a separate XML file, including its options, order and encrypted passwords; it does not save application settings or change the default file. The application's default server, settings and scripts files cannot be selected as the export destination.

**Load** imports a server-list XML file and, after confirmation, replaces the current server rows. It does not change application settings or automatically overwrite the default server file. Use **Save** afterward if the imported list should become the default at the next startup. Import is blocked while server operations are active. If credentials are encrypted, the decryption password is requested before replacing the current list. Older server files without an order value default to 0.

If the default settings or server file cannot be loaded, default saving is disabled to protect the existing file. Check the log and restore or repair the file. If saved credentials cannot be decrypted, the application warns before replacing them on a later save.

## Credential protection and compatibility

When a server list contains passwords, saving asks for an encryption password. Keep this password safe: it is needed to load those credentials. New password entries use the versioned `RU2` format: AES-256-CBC encryption and HMAC-SHA256 authentication, with a random salt and IV per entry and PBKDF2-HMAC-SHA512 with 220,000 iterations. The HMAC is checked before decryption and binds the entry to its server name. Windows CNG accelerates key derivation when available; the .NET implementation is the fallback.

Existing legacy files remain readable and are not rewritten merely by opening or importing them. On the next explicit save or export, passwords are written in the new format. Legacy encryption did not authenticate passwords, so an incorrect decryption password is not always detectable for old entries. Verify the credentials and keep a backup before replacing an old file. Older versions of RemoteUpdate cannot read the `RU2` format.

Only saved password values are encrypted and authenticated; server names, usernames, settings and saved scripts remain readable in XML. The authentication covers individual password entries, not the complete file or its row order. Use a strong encryption password and protect access to the application directory and backups. Key derivation runs per password and remains synchronous, so loading or saving many credentials can still make the interface temporarily unresponsive.

## Diagnostics and application updates

The main window reports local WinRM/TrustedHosts status. **Fix it** can change the local WinRM startup type, start the service, and set TrustedHosts to `*`; elevation may be requested. Setting `*` replaces the configured TrustedHosts value and broadens trust, so review the security implications and use an appropriately restricted configuration when possible.

RemoteUpdate checks the latest GitHub release at startup. When an update is offered, clicking the notification downloads the release executable and attempts to replace the current executable after the application closes, retaining a `.bak` backup. The update check compares assembly identity and version; the project does not configure assembly signing, so do not treat that check as a publisher-signature verification. Updates also require write access to the application directory.

For connection problems, check DNS, the remote WinRM service and firewall, credentials and permissions, the configured virtual-account name, and the session log. A successful ping does not guarantee that WinRM or update installation will succeed.

## Building from source

Open `RemoteUpdate.sln` in Visual Studio with .NET desktop development and the .NET Framework 4.7.2 targeting pack installed. Restore the solution's NuGet packages and build the desired Debug or Release configuration. The executable is produced under `RemoteUpdate/bin/Debug` or `RemoteUpdate/bin/Release`.

Feedback and feature requests are welcome via [email](mailto:info@aima.at?subject=RemoteUpdate).
