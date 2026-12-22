# Braiins OS firmware research notes (2026-12-23)

## Catalog/feed observations

- `https://feeds.braiins-os.com/` is a public Apache-style directory index, not a single JSON catalog. It contains release directories (`YY.MM[.patch]`) and platform directories such as `am3-bbb`, `cvitek-bm1-am2`, `stm32mp157c-ii2-bmm1`, `zynq-bm3-am2`, and `am2-s17`.
- `https://feeds.braiins-os.com/latest/` currently contains only SD-card image files (AM2-S17 and AM3-BBB). It is not a complete catalog of on-device upgrade archives.
- Release directory `https://feeds.braiins-os.com/26.11.1/` contains signed `.tar.gz` SSH/upgrader packages for Zynq and Cvitek, a `.img` for AM3-BBB, and a nested control-board platform directory. Each image/archive has detached `.asc` and `.checksum` companions where listed.
- A platform-specific repository directory such as `https://feeds.braiins-os.com/26.11.1/stm32mp157c-ii2-bmm1/` contains OpenWrt-style `Packages`, `Packages.gz`, `Packages.sig`; this is package-repo metadata, not a monolithic image.
- `https://feeds.braiins-os.com/24.04.1/` independently demonstrates multiple board-specific outputs in one release: `am2-s17`, `am3-bbb`, `zynq-bm3-am2`, `cvitek-bm1-am2`; each package has a distinct filename and checksum/signature.
- Feed GPG public key: `https://feeds.braiins-os.com/braiins-os.gpg.pub`. Official Braiins download FAQ explicitly instructs verifying downloaded image authenticity/integrity with this GPG key.
- The plain image host returned HTTP 403 to a direct Python fetch for some files during research; web extraction could read directory listings and an `.asc` signature. Do not assume all feed payloads are anonymously downloadable via arbitrary client without testing from the target application environment.

## Official compatibility / installation guidance

- Braiins Academy install page: `https://academy.braiins.com/braiins-os/installation/install`. For S19/S21, Braiins recommends Braiins Toolbox for remote batch install and says it supports Zynq/Xilinx, Amlogic, BeagleBone Black and Cvitek/CV1835. SD-card boot is separately documented only for Zynq/Xilinx and BBB; SD flashing must write the disk image, not copy the file.
- Official firmware page: `https://braiins.com/os-firmware/download`. It lists current 26.11 SD card support, explicit model list, and board restriction for BBB. It also recommends Toolbox for batch installs. This is important evidence that feed image target must not be guessed from ASIC marketing model alone.
- Braiins Toolbox firmware docs: `https://academy.braiins.com/en/braiins-toolbox/cmd-firmware`. Firmware UI/CLI offer install, restore, upgrade; installation checks hardware compatibility before running. CLI has distinct `firmware install`, `restore`, `upgrade` commands and `--target-version`; this strongly cautions against treating any feed archive as a user-uploadable upgrade image.
- Official Braiins Public REST OpenAPI: `https://developer.braiins-os.com/latest/openapi.html`. It documents `POST /api/v1/upgrade/system-upgrade` as multipart/form-data, metadata-first stream then data, with metadata fields `disable_cleanup`, `discard_settings`, `hash`, `size`; response may say another system task is already in progress. It also documents `POST /api/v1/upgrade/restore-stock`, which continues asynchronously and is unsupported on some platforms (example BMM) or SD-card installations. There is no documented generic `firmware install` or hardware discovery API in this REST OpenAPI excerpt. Must use strict image type / device compatibility checks, not generic POST arbitrary files.
- OS upgrade doc: `https://academy.braiins.com/braiins-os/installation/upgrade`: upgrades supported Antminer S19/S21 devices via Braiins Toolbox.
- Official forum/third-party sources are not authoritative; do not base image compatibility on them.

## Design constraints inferred for app implementation

1. Discover actual model and control-board identifier from miner details/identity or a supported read endpoint; never infer control board only from ASIC model. If board cannot be confirmed, prevent matching/apply and provide manual docs route.
2. Catalog items need separate type/action: system-upgrade upload archive vs SD-card image vs package feed. Do not show SD `.img` or package repo `Packages` as an online REST upgrade candidate.
3. Enforce HTTPS-only feed downloads, response size limits, SHA-256 checksum verification, and detached GPG signature verification against the official key (pin/fingerprint it after verifying its identity). Do not auto-run unsupported feed scripts or shell commands.
4. Before any device mutation: per-device compatibility preview, explicit selection, one-device test first; warn device will be temporarily unreachable; bounded concurrency (initial experiment default 1), cancellation only before upload starts; do not retry ambiguous POST.
5. Preserve device settings as the user chooses and use API fields `discard_settings` / `disable_cleanup` only with clear semantics. Set `size`/`hash` over exact upload bytes. Server response/HTTP success may start an asynchronous task, not mean the upgrade completed; poll documented task/state endpoint if one is documented, otherwise mark as accepted/monitoring, not complete.
6. The experimental release must clearly label firmware management beta and say not validated on physical miners until a test ASIC has been used.

## v0.5.0 implementation and verification status

- Added strict mapping from REST platform/control-board SoC pair to `zynq-bm3-am2` or `cvitek-bm1-am2`; unknown, conflicting and all other identities are blocked. ASIC marketing model is displayed, not used as a compatibility substitute.
- Added official-feed directory parsing and SSH archive filtering, 100 MiB bounded download, SHA-256 sidecar comparison, and detached OpenPGP verification against fingerprint `210C54F2DED0F605F54A0A8F51B09A57616D9548`.
- Verified the actual application's `BraiinsFirmwareFeedClient` end-to-end against the official Zynq BM3 AM2 26.11.1 SSH archive (26,258,240 bytes): checksum and pinned-key signature both passed. An independent `sha256sum`/GnuPG check of the same artifact also passed.
- Implemented metadata-first multipart POST using exact archive size/hash; only HTTP 204 is reported as accepted, HTTP 409 as another active task, and no automatic retry is performed. 204 is explicitly not treated as upgrade completion.
- The WPF workflow is labeled experimental and provides per-device identity/compatibility preview, explicit confirmation, settings-preservation default, and sequential submission. Initial install from stock firmware is explicitly left to Braiins Toolbox.
- Validation performed without any ASIC: Linux Release build with Windows targeting and the repository test harness passed. No physical miner was available/used; Windows interactive UI and real-device upgrade/reboot behavior remain unverified and must be tested first on one approved device.

## Follow-up research for v0.5.1: AML and BBB

- Official protobuf enum source: `https://raw.githubusercontent.com/braiins/bos-plus-api/main/proto/bos/v1/miner.proto`. `Platform`: `PLATFORM_AM2_S17=2`, `PLATFORM_AM3_BBB=3`, `PLATFORM_AM3_AML=4`; `ControlBoardSocFamily`: `BBB=2`, `AML=3`. These identifiers are independent fields; do not classify a board from ASIC marketing model alone.
- Official `https://feeds.braiins-os.com/23.10.1/` lists `braiins-os_am2-s17_ssh_2023-11-20-0-b982cd98-23.10.1-plus.tar.gz` (38,788,222 bytes) plus `.asc` (833 bytes) and `.checksum` (131 bytes). Feed inventory across 79 release directories found no newer AM2-S17 SSH archives after 23.10.1.
- The actual application's `BraiinsFirmwareFeedClient.DownloadAndVerifyAsync` was run against that AM2-S17 SSH archive; it downloaded 38,788,222 bytes and passed both the official SHA-256 checksum and pinned Braiins detached-signature verification. The previous candidate enumeration did not return it because the v0.5.0 parser only recognized Zynq/Cvitek platform names; v0.5.1 adds a strict matcher for `am2-s17` SSH archive names.
- Official Toolbox firmware docs show an example upgrading a `BBB/NAND` miner via system-upgrade using `firmware_2023-05-04-0-9b223345-23.03.1-plus_omap.tar`. The official release index `https://feeds.braiins-os.com/23.03.1/` has BBB `.img` and sidecars but no `*_omap.tar`; the nested `23.03.1/am2-s17/` directory contains only repository metadata. The official `https://feeds.braiins-os.com/am3-bbb/` index lists only `sd-firmware_*_omap...` images and sidecars (through 26.11.1); no NAND `_omap.tar` is exposed there. The Toolbox example is evidence of a Toolbox-mediated BBB/NAND route, not a public REST-compatible feed artifact.
- Braiins installation page says Toolbox remote installation supports S19/S21 control boards (Zynq/Xilinx, Amlogic, BBB, Cvitek), while SD boot is separately described for Zynq and BBB. The Toolbox flow performs its own hardware compatibility checks.
- v0.5.1 enables only exact `AM2_S17 + AML` → `am2-s17`, labels that available SSH artifact as legacy BOS 23.10.1, and does not map `AM3_AML` without an applicable verified archive. BBB stays excluded from this REST updater unless a correctly signed/verified NAND bundle can be retrieved and mapped to exact BBB identity. Never upload an SD `.img` through `system-upgrade`; use official Braiins Toolbox for BBB and initial installation.
- No firmware was sent to any real ASIC. Physical update behavior and Windows interactive UI remain untested; use a separately approved one-device validation before operational use.
