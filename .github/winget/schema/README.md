# winget manifest schemas

The JSON schemas for winget manifest version 1.10.0, copied from
[microsoft/winget-cli](https://github.com/microsoft/winget-cli/tree/master/schemas/JSON/manifests/v1.10.0)
(MIT License, Copyright (c) Microsoft Corporation). `.github/scripts/winget_manifests.py check`
validates the release's manifests against them, so the check needs no network access and doesn't
change when Microsoft publishes a newer schema.
