# Rojo Manager

Serve [Rojo](https://github.com/rojo-rbx/rojo) projects by right-clicking their folder, and manage them all in one window instead of a terminal each. It runs on Windows and Linux.

![The Rojo Manager window, with a list of projects and the output of the selected one](docs/screenshot.png)

This is an unofficial tool. The Rojo team didn't make it and doesn't support it.

## Install

Download the file for your system from the [releases page](https://github.com/sickbadassdragon/rojo-manager/releases). If you don't have Rojo yet, the app offers to install it the first time it opens.

- **Windows:** run the `setup.exe`. It isn't signed, so Windows may say the publisher is unknown. Choose **More info**, then **Run anyway**.
- **Ubuntu, Debian and Mint:** install the `.deb` with `sudo apt install ./rojo-manager_1.0.0_amd64.deb`.
- **Other Linux:** unpack the `.tar.gz` and run `./install.sh`.

To update, install the newer version over the old one. The app tells you when there is one.

## Use

Right-click a project folder and choose **Serve with Rojo**, or **Serve with Rojo on port** to pick the port. On Windows 11 these are under **Show more options**. You can also drop a folder on the window or use **Add project**.

In the window you can:

- start, stop and restart projects, read their output, and see whether Studio is connected
- pin projects so they stay in the list after a restart
- create a new project whose first sync changes nothing in your place
- install or update the Rojo plugin in Studio

On Windows, projects stay in the list when you move or rename their folder, as long as it stays on the same drive. Projects you delete are taken off the list.

Closing the window keeps the app in the system tray. You can change that in **Settings**, along with the right-click entries and whether the app starts with your computer.

## Uninstall

Open **Settings** and choose **Uninstall**. If you installed the `.deb`, run `sudo apt remove rojo-manager`.

Your projects and Rojo stay. The project list is kept in the `.rojo-manager` folder in your home folder, which you can delete.

## Privacy and license

Rojo Manager collects nothing. It contacts GitHub to look for new versions and to download Rojo and its plugin.

The code is under [0BSD](LICENSE.txt), so you can do anything you like with it. The libraries it includes have [their own licenses](THIRD-PARTY-NOTICES.txt).

<br>

---

<p align="center"><b>"Vibecoded with Claude"</b>™</p>
