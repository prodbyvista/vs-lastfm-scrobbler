
            :'' __` '              ' _/   @_
      -L_____d88@@                :d@@'' d8@_
       `@888888@@@             . d88@  _808@L
         V888888@@'          , _00@@L J888@@L .
         :J88888@8`           d008@P   `88@@
           J008888          .0%088@ ', .J8@L'
           '000088L        :%%0088P   ':J0P:                 ,
          ' `%0008L`       d%%0088  `  .J"               '.__L:
             %%%000' : `  _#%%0080   .     :       :  ___%%0P
      ;______##%%00L ,    ##%%%0%%_            _d########%00 `
      .`A%%####%%%%%_    d##%%%%%%#%%_  ` , ._###%%000%%%00L
        ' "%%%%%%%%%%    ####%%%%%%%%%" ` ' d##%%00""""P%%%
       '      "####%%L  d$###%%P,  '      ' ####%%_,`    `Y:`.
             :`#$#####_:$$$##%%`            J######$b__.  `
             ' ,$$$####_*$$#%%^ `           ``######$$$$$_  `
                J$$$$$$**$$##P,.'              :~"V###$$$$$
                 J*$$$$$$$##P              __ `  ,   **$$$#
                 ,*****$$$#P:.             d**__,`  _++*$#$,
                   *****$$P                ++**++++++**$#$
                .   +***$P               :++****$**$$$$P"
                     A**P                d+**PP"""~`   ,
                      VP                `~`

=====================================================================
  V's Last.fm Scrobbler                                  made by Vista
=====================================================================

A small app that sits in your Windows tray and scrobbles what you play
in Apple Music (or iTunes) to your Last.fm profile.

It also shows:
  - what you're playing on your Last.fm profile ("now playing")
  - what you're playing on Discord (optional)
  - notifications for scrobble milestones
  - your stats: today, this week, this month, this year, your streak

  You don't need Last.fm Pro. Without it Last.fm doesn't let the app
  read your old scrobbles (that's new since December 2026), so stats
  and milestones start on the day you install it and only count what
  you play on this PC. Everything else works the same.


---------------------------------------------------------------------
 WHAT YOU NEED
---------------------------------------------------------------------
  - Windows 10 or 11
  - Apple Music (the app from the Microsoft Store) or iTunes
  - A Last.fm account

  Spotify isn't needed here: Spotify scrobbles to Last.fm on its own
  (Spotify > Settings > connect Last.fm).


---------------------------------------------------------------------
 INSTALLING (about 5 minutes)
---------------------------------------------------------------------

 1. PUT THE FOLDER SOMEWHERE
    Unzip this folder to a place you'll keep it, for example
        C:\Last.fm Scrobbler
    or a folder on another drive. NOT inside "Program Files" (the app
    saves its settings next to itself, and Windows blocks that there).

 2. DOUBLE-CLICK  Install.bat
    The app is built on your PC from the code in the Source folder,
    using a tool that's already part of Windows. A black window shows
    up for a few seconds, then the app starts. Look for the green
    Last.fm icon in the tray (bottom right, maybe behind the little ^
    arrow next to the clock).

    If Windows shows a security warning ("Windows protected your PC"
    or "Do you want to run this file?"): click "More info" > "Run
    anyway", or "Run". Windows asks because the app comes from the
    internet and isn't signed (a certificate costs money every year).
    You don't have to trust it blindly: all the code is in Source\.

 3. GET YOUR OWN LAST.FM API KEY (free, one time)
    Every user needs their own key. The Settings window opens by itself
    the first time.
      a. Go to  https://www.last.fm/api/account/create
         ("Get an API key" in the app opens it too. Log in to
         Last.fm if it asks)
      b. Fill in:
           Contact email ........ your email
           Application name ..... anything, e.g. "My Scrobbler"
           Description .......... anything, e.g. "Scrobbles Apple Music"
           Callback URL ......... leave empty
           Homepage ............. leave empty
         and click Submit.
      c. You now see an "API key" and a "Shared secret". In Settings,
         click  "Connect to Last.fm..."  and paste both there.
      You can always find them again at  https://www.last.fm/api/accounts

 4. CONNECT
      a. In that window, click  "1. Connect"
         Your browser opens. Click "Yes, allow access".
      b. Back in the app, click  "2. I've allowed access"
         It now says "connected as <your name>".

 5. FINISH
    Tick "Start with Windows" if you want it to run all the time
    (recommended), then click  "OK".

  Done. Play a song in Apple Music: after half the song (or 4 minutes)
  it shows up on your Last.fm profile.


---------------------------------------------------------------------
 USING IT
---------------------------------------------------------------------
  Everything is in the tray icon:
    - Rest the mouse on it: what's playing, with the album cover,
      a level meter and how far into the song you are.
    - Right-click it: the menu (pause, stats, history,
      settings, ...).
    - Double-click it: Settings.

  The dot on the icon:
    green ............. playing
    no dot ............ nothing playing
    grey .............. scrobbling paused
    orange ............ offline, scrobbles are saved and sent later
    red ............... not connected to Last.fm (open Settings)

  Nothing gets lost when you're offline: scrobbles wait and are sent
  when the internet is back (Last.fm accepts them up to 14 days late).

  Menu items:
    the first five open the app window, which has a tab for each:
        stats .......... today / week / month / year, the last 30 days,
                         this week's top artists and tracks
        history ........ your last 50 scrobbles and whether they arrived
        log ............ what the app did (for when something's wrong)
        settings, about
      Ctrl+Tab switches tabs, Esc closes the window.


---------------------------------------------------------------------
 DISCORD (optional)
---------------------------------------------------------------------
  Shows "Listening to Apple Music" with the song and cover on your
  Discord profile.
    1. Go to  https://discord.com/developers/applications
       and click "New Application". Name it  Apple Music
       (that's the name Discord shows: "Listening to Apple Music").
    2. Copy its "Application ID".
    3. In Settings, click "Enter app ID...", paste it there, and
       tick "Show what I'm playing". The line below it says whether
       it's connected.

  No cover on Discord for some albums (your own, for example)? Tick
  "Upload covers Discord can't find". The app then uploads the cover
  Apple Music shows, once per album, to catbox.moe. It's just the
  picture, but anyone who has the link can see it. Off by default.

  The Discord desktop app must be running, and in Discord:
  Settings > Activity Privacy > "Share your detected activities" on.


---------------------------------------------------------------------
 WHAT GETS SENT WHERE
---------------------------------------------------------------------
  Last.fm ........ the songs you play, with your login
  Apple .......... artist, album or song name, to look up a cover
                   when Apple Music didn't give the app one
  GitHub ......... asks for the newest version when the app starts
                   (can be switched off in Settings)
  Discord ........ the song that's playing, to the Discord app on
                   your PC (only if you switch it on)
  catbox.moe ..... covers, as public links (only if you switch it on)

  Nothing goes to Vista, and there's no tracking.


---------------------------------------------------------------------
 WHAT'S IN THE FOLDER
---------------------------------------------------------------------
  V's Last.fm Scrobbler.exe   the app (appears after Install.bat)
  Install.bat                 builds the app; run it again after updates
  Source\                     the app's code
  Data\                       your settings, saved scrobbles, log
                              (your shared secret and login are
                              encrypted, only your Windows account can
                              read them)
  README.txt                  this file
  LICENSE.txt                 MIT license: free to use, change and share,
                              as long as the copyright notice stays
                              (the font on the screens is by VileR,
                              int10h.org, under CC BY-SA 4.0: see
                              Source\PxPlus_ToshibaSat-LICENSE.txt)


---------------------------------------------------------------------
 UPDATING
---------------------------------------------------------------------
  The app checks for a new version each time it starts (Settings >
  "Check now" checks right away). When there is one, you
  get a notification, and the tray menu shows "Update to version ..." at the
  top. Click it: the app downloads the new version, closes, builds it
  and starts again (about a minute). Settings, saved scrobbles and
  plays stay. You can switch the check at startup off in Settings.

  By hand: download the newest zip from
      https://github.com/prodbyvista/vs-lastfm-scrobbler/releases
  unzip it over the old folder (say yes to replacing files) and
  double-click Install.bat again.


---------------------------------------------------------------------
 REMOVING IT
---------------------------------------------------------------------
  1. Settings: untick "Start with Windows", then OK.
  2. Right-click the tray icon > Exit.
  3. Delete the folder.
  4. If you like, take away its access to your account:
     https://www.last.fm/settings/applications
  The only thing left on the PC is a small entry in the registry with
  the app's name and icon for its notifications:
     HKEY_CURRENT_USER\Software\Classes\AppUserModelId


---------------------------------------------------------------------
 IF SOMETHING DOESN'T WORK
---------------------------------------------------------------------
  "Install.bat says Build FAILED"
     Send Vista the file  Source\build_log.txt

  "Could not find the .NET Framework 4 C# compiler"
     Open "Turn Windows features on or off" (search for it in the
     Start menu), tick ".NET Framework 4.8 Advanced Services", OK,
     then run Install.bat again.

  "It says Apple Music support NOT included"
     It still works with iTunes, but not with the Apple Music app.
     Send Vista the file  Source\build_log.txt

  "Nothing gets scrobbled"
     - Is the dot red? Open Settings and connect again (step 4).
     - Is it grey? Right-click > "Resume scrobbling".
     - Songs shorter than 30 seconds are never scrobbled (Last.fm rule).
     - Right-click > "Log" shows what's going on. "Write diagnostics"
       adds a full report you can send to Vista.

  "No tray icon"
     It may be hidden behind the ^ arrow next to the clock. Drag it
     onto the taskbar to keep it visible.

=====================================================================
