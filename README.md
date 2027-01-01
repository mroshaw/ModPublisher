# Mod Publisher

Mod Publisher is a Unity Editor tool for managing mod versions and publishing generated mod archives to Nexus Mods and GitHub Releases.

## Installation

Install the package from its Git repository with Unity Package Manager:

1. Open **Window > Package Manager**.
2. Open the **+** menu and choose **Add package from git URL**.
3. Enter `https://github.com/mroshaw/ModPublisher.git`.
4. Open **Tools > Mod Publisher** after Unity finishes compiling.

## Configuration

Connection details are configured in **Publishing Connections**. The GitHub owner and repository are serialized in `Assets/ModVersionSettings.asset` alongside the project's mod settings, so they can be tracked in version control. API credentials are saved separately in the current user's Unity Editor preferences and are shared between projects; they are not written to the settings asset.

When upgrading from the global repository setting, enter the GitHub owner and repository once in each project. The old global destination is deliberately not copied because it may belong to another project.

The connection section starts collapsed to keep credentials out of the way during normal publishing. Expand it when credentials or the GitHub repository details need to be changed.

- **Nexus personal API key**: the personal key used by the Nexus Mods API.
- **GitHub repository owner**: the user or organisation that owns the mod repository.
- **GitHub repository name**: the shared repository that receives every mod release.
- **GitHub personal access token**: use a fine-grained token with **Contents: write** permission for the repository.

Each mod entry has a **Publishing Sites** flags field. Check **Nexus**, **GitHub**, or both. Existing entries default to Nexus. Site-specific metadata remains on the mod:

- Nexus stores the file group, game/mod identifiers, short description, description file, file description, and upload behavior.
- GitHub stores the tag/title templates, optional target branch or commit, draft/prerelease state, and generated-release-notes preference.

For the first Nexus upload, create the mod page on Nexus, enter its **Game Domain** and **Game Scoped Mod Id**, and leave **File Group Id** blank. Publishing creates a new file and automatically saves its returned Group ID for future versions. The ID is saved as soon as the file is created, even if adding the change log or publishing to another site subsequently fails. To update an existing file, enter its Group ID from the file's API Info dialog. A missing or invalid existing Group ID is reported as an error; it does not trigger automatic file creation. Nexus currently marks the file creation endpoint as experimental.

Publishing to Nexus also updates the mod page's text, before the ZIP is uploaded:

- **Short Description**: the plain-text summary, up to 350 characters. Leave it blank to keep the page's current summary.
- **Description File**: a text file containing the BBCode source of the page's Description. Leave it empty to use `Assets/Mods/<mod folder>/media/NexusDescription.txt`, where the mod folder is the one containing the mod's Manifest, or its plugin script if the Manifest is stored elsewhere. If no file is found, the page's current description is kept. An empty file is reported as an error.

To update only this text, click **Update Nexus meta** next to the mod's **Publish** button. No file is uploaded, the archive does not need to be built, and the mod's version is unchanged. The button is available when **Nexus** is checked in the mod's Publishing Sites.

To copy the text the other way, click **Get Nexus meta**. It sets the mod's Short Description and creates or updates its description file with the BBCode source from the Nexus page, asking first if that would replace different text. If **Description File** is empty, it is then set to that file. Text that is blank on Nexus is ignored.

Each publish or meta update replaces the page's text, including any edits made on the Nexus site. If the page update fails, nothing is uploaded. These fields need the **Game Domain** and **Game Scoped Mod Id**, and your Nexus account must be on the mod's team. The **File Description** field is separate: it describes the uploaded file. Nexus currently marks the mod page update endpoint as experimental.

Use **Add Mod** below the mod list to create a clean entry for a first `1.0.0` release. Increasing the list size manually is also supported; new entries are reset to the same defaults instead of inheriting the previous mod's values.

The GitHub owner and repository apply to all mods in the current project. For example, configure `mroshaw/SubnauticaThunderKitMods` in the Subnautica project and `mroshaw/BelowZeroThunderKitMods` in the Below Zero project.

## GitHub release naming

GitHub templates support these tokens:

- `{displayName}`: the mod entry's friendly name.
- `{archiveName}`: the ThunderKit manifest identity name, also used for the staged ZIP filename.
- `{version}`: the current semantic version without a leading `v`.

The defaults are:

- Tag: `{archiveName}-v{version}`
- Release title: `{displayName} v{version}`

For a display name of `Auto Locker Labels SV`, a manifest identity of `AutoLockerLabels_SN`, and version `1.6.3`, these produce `AutoLockerLabels_SN-v1.6.3` and `Auto Locker Labels SV v1.6.3`.

## Publishing

Set **Release Pipeline**, above the mod list, to the ThunderKit pipeline that builds a release, such as `Build and Deploy (Release)`. The setting is saved in `Assets/ModVersionSettings.asset`, so it is set once per project. The pipeline must create `ThunderKit/NexusMods/<manifest-name>.zip`.

1. Close the game if the pipeline deploys to it.
2. Expand the mod's publishing row and enter its **Change Log For Next Publish**.
3. Click the mod's **Publish** button and confirm the listed targets.

Publish then runs the pipeline with the mod's Manifest, whichever Manifest is assigned to the pipeline itself. The mod's previous ZIP is deleted first, and nothing is published if the pipeline fails or does not create a new ZIP. If errors were logged to the Console during an otherwise successful build, you are asked whether to publish. The build runs again on every publish, including when retrying a failed upload. It will not start while Unity is compiling or in Play mode.

If **Release Pipeline** is empty, nothing is built and the existing ZIP is published, so build/deploy the mod first.

Each publishing row can be collapsed or expanded by clicking its mod name. Collapsed rows keep the mod name, version, and current published version visible, while hiding the version and publishing controls. Rows start collapsed, and their collapsed state follows the mod when the list is sorted.

The same staged ZIP and change log are sent to every checked site. Targets run independently, so a failure on one does not prevent the remaining selected targets from being attempted. Each mod has its own change log, saved in `Assets/ModVersionSettings.asset`. It is cleared once the mod has been published successfully to every checked site. If any site fails or the upload is cancelled, it is kept so you can publish again.

GitHub publishing checks for a release with the requested tag. If found, it overwrites the title, change log, and draft/prerelease settings, deletes all previous release assets, and uploads the current ZIP as the release's only asset. The existing tag is kept. Generated release notes are refreshed when enabled. Otherwise, it creates a release, using the existing tag if one is already present. The selected token must have access to the configured repository. Previous assets are deleted before uploading the new ZIP; if the upload fails, publish again to upload it.
