# Templates and portability
File > Export selected as template creates a reusable template. File > Import > Ketarin XML backup or template can populate supported placeholders. Tools > Refresh selected job from template updates a job from a newer template; review before applying. Imported jobs and templates can contain executable commands.

Keep the app in a writable folder. Profile files may live beside it in Database or elsewhere. Preferences/shared variables have separate per-user storage; see [migration](migration.md). Portable settings exports can carry supported preferences but do not transfer all user data, and Windows-protected credentials may need reconfiguration.

Tools > Remap download paths helps with drive changes. Back up your workspace and files first, verify mapped previous file and retained revision paths, and check a few jobs before updating. The [original wiki](https://github.com/canneverbe/Ketarin/wiki) provides historical template/portability background.
