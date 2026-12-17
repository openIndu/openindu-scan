# Optional vendor SDK notices

This repository contains scanner SDK adapter source code but does not include KEYENCE, HIKROBOT, or Cognex SDK binaries. Developers must obtain any SDK files directly from the relevant vendor and install them locally as described in [`README.zh-CN.md`](README.zh-CN.md).

The Apache License 2.0 covering this repository does not apply to vendor SDKs. Each vendor's software, documentation, and runtime components remain subject to their own license terms. This file is informational and does not grant any right to use, modify, or redistribute vendor materials. Review the license shipped with the exact SDK package before use or downstream distribution.

## KEYENCE SR SDK

- Optional local package: SR SDK x64, for example version 8.71.
- Vendor page: https://www.keyence.com/support/user/barcode/sr-x/program/
- Expected local assemblies: `Keyence.AutoID.SDK.dll`, `Communication.dll`, `VncClientControlCommon.dll`, and `VncClientControlCommonLib.dll`.
- Copyright and all other rights remain with KEYENCE Corporation.

## HIKROBOT MvCodeReader SDK

- Optional local package: IDMVS MvCodeReader SDK for Windows x64.
- Vendor page: https://www.hikrobotics.com/cn/machinevision/visionproduct/?id=237&typeId=189
- Expected local files: `MvCodeReaderSDK.Net.dll` and the matching x64 runtime libraries.
- Copyright and all other rights remain with Hangzhou Hikrobot Technology Co., Ltd. Third-party runtime components, if any, remain under their respective licenses.

## Cognex DataMan SDK

- Optional local package: DataMan SDK installed from Cognex software.
- Vendor portal: https://support.cognex.com/
- The SDK is not included in this repository. Follow the license terms that accompany the installed version.
