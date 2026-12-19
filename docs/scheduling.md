# Scheduling and connection settings
Preferences > Global settings > Scheduling is disabled by default. Choose Daily (default) with local HH:mm time, or an interval in minutes. Choose check/update, select profiles (Select all or Clear all), and apply.

Ketarin must remain running; it can be minimized to tray. Busy operations and editors delay the schedule. Scheduling does not install updates automatically or create a Windows Task Scheduler service.

In global connection settings, Download speed limit is KiB/s (0 = unlimited). Parallel jobs is distinct from segmented HTTP downloads. External tools and browser transfer paths may not use the internal rate limiter.

Retries, connection timeout and detailed network logging help diagnose slow sources. The internal HTTP client staggers TCP attempts to alternate DNS addresses; it does not permanently hardcode a server IP.
