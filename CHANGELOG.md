# Mod Publisher

## Changelog

### Unreleased

- Fixed uploads stopping without an error when Unity reloaded scripts after the Release Pipeline finished. Script reloads now wait until publishing ends.
- Added a project-wide "Release Pipeline" setting. When set, publishing first runs that ThunderKit pipeline with the mod's Manifest, and only publishes if it succeeds and creates a new ZIP.
- Added a Nexus Mods "Description File" property containing the mod page's BBCode description, defaulting to `Assets/Mods/<mod folder>/media/NexusDescription.txt`.
- Added a Nexus Mods "Short Description" property for the mod page's plain-text summary.
- Added an "Update Nexus meta" button to each mod that updates the Nexus page's short description and description without publishing files.
- Added a "Get Nexus meta" button to each mod that copies the Nexus page's short description and BBCode description into the mod.
- Renamed the Nexus Mods "Description" property to "File Description". Existing values are kept.
- Moved the change log for the next publish from a shared box to each mod's publishing row. It is cleared once the mod is published successfully to all of its selected sites.
- Reference Newtonsoft.Json directly instead of the Plastic SCM copy in publishing clients and tests.
- Replace an existing GitHub release's details and all assets for the requested tag with the current publishing values and ZIP, preserving the tag.
- Moved the GitHub owner and repository into the project's ModVersionSettings asset to prevent publishing to another project's repository and allow version control. Configure the destination once per project after upgrading.
- Included the repository and requested tag in GitHub publishing errors.

### Version 1.1.1

- Changed Publishing Connections to a foldout that is collapsed by default.
- Moved the GitHub repository name from individual mods into the shared publishing connection.

### Version 1.1.0

- Added GitHub Releases publishing with ZIP asset uploads.
- Added per-mod publishing-site selection for Nexus Mods and GitHub.
- Added configurable GitHub tag and release-title templates.
- Moved publishing orchestration behind a common target interface for easier addition of more hosting sites.

### Version 1.0.0

- Initial release

