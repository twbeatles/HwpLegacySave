# 업데이트 매니페스트

`latest.json`은 릴리스 워크플로(`.github/workflows/release.yml`)가 `v*` 태그를 빌드할 때 만들어 main에 커밋합니다. 런처는 아래 주소에서 이 파일을 읽습니다.

```text
https://raw.githubusercontent.com/twbeatles/HwpLegacySave/main/updates/latest.json
```

형식은 평면 JSON입니다. `signature`는 아래 서명 대상 문자열에 대한 ECDSA P-256/SHA-256 서명(IEEE P1363, base64)입니다.

```text
hwpsavehook-update-v1
version=<버전>
artifact_url=<HTTPS ZIP 주소>
sha256=<소문자 16진>
size=<바이트>
expires_at=<UTC ISO-8601>
```

- 개인키는 저장소에 두지 않습니다. GitHub 저장소 Secret `HWPSAVEHOOK_UPDATE_PRIVATE_KEY`에만 등록합니다.
- 공개키는 `private/save-hook/core/Update/UpdateInstaller.cs`의 `PublicKeyBase64`에 들어 있습니다. 키를 바꾸면 이전 버전 런처는 새 매니페스트를 받아들이지 않습니다. 그때는 수동 업데이트를 안내해야 합니다.
- 서명하지 않은 임시 매니페스트를 커밋하지 마세요.
- 릴리스 워크플로는 현재 main에 게시된 버전보다 낮은 매니페스트를 거부합니다. 같은 버전의 재게시는 허용합니다.
- 릴리스와 만료 갱신은 게시 전에 `update-verify --version V --artifact ZIP --manifest FILE`을 실행합니다. 이 명령은 제품의 공개키로 서명과 만료를 확인하고, 게시 버전과 ZIP의 크기·해시를 대조합니다.
- `expires_at`은 서명 시점부터 1년입니다. 릴리스가 오래 없어도 만료되지 않도록 `.github/workflows/renew-manifest.yml`이 매월 1일 확인합니다. 만료까지 90일 미만이면 같은 릴리스 ZIP을 내려받아 해시가 매니페스트와 같은지 확인한 뒤 만료 시각만 새로 서명해 main에 커밋합니다. Actions에서 `force`를 켜고 수동 실행할 수도 있습니다.

직접 서명하려면 다음 명령을 씁니다.

```powershell
$env:HWPSAVEHOOK_UPDATE_PRIVATE_KEY = Get-Content <개인키 파일>
dotnet private/save-hook/launcher/bin/Release/net10.0-windows/win-x64/hwp-save-hook.dll update-sign `
  --version 1.2.1 --artifact HwpSaveHook-win-x64.zip `
  --url https://github.com/twbeatles/HwpLegacySave/releases/download/v1.2.1/HwpSaveHook-win-x64.zip `
  --out updates/latest.json
```

## 검증 빌드 목록

`verified-builds.txt`는 런처 배포 없이 새 한글 빌드를 검증 빌드로 올리는 원본 목록입니다. main에 올리면 `.github/workflows/publish-builds.yml`이 같은 Secret으로 서명해 `verified-builds.json`을 커밋합니다. 런처는 창을 열 때 아래 주소에서 받습니다.

```text
https://raw.githubusercontent.com/twbeatles/HwpLegacySave/main/updates/verified-builds.json
```

서명 대상 문자열은 다음과 같습니다. 업데이트 매니페스트와 첫 줄이 달라 서로 바꿔 쓸 수 없습니다. `builds`는 `SHA256|MVID|0xTOKEN|제품|버전`을 `;`로 이은 값입니다.

```text
hwpsavehook-builds-v1
issued_at=<UTC ISO-8601>
expires_at=<UTC ISO-8601>
builds=<항목들>
```

- GUI·더블클릭·CLI는 다운로드와 서명 검증을 마친 뒤 설정 폴더별 프로세스 간 잠금을 얻고 캐시를 다시 읽습니다. 기존에 검증된 목록보다 `issued_at`이 나중인 목록만 저장합니다. 잠금을 얻지 못하거나 기존 파일을 읽는 중 입출력 오류가 발생하면 해당 갱신을 중단합니다. 만료(180일)되면 내장 목록만 씁니다. 워크플로는 매월 1일 만료 60일 전부터 다시 서명합니다.
- 목록에 있어도 런처는 파일의 MVID·토큰·IL 지문과 추가 변환 경로 여부를 다시 확인합니다. 하나라도 다르면 적용하지 않습니다.
- 실기 검증을 마친 빌드만 넣습니다. 줄은 `hwp-save-hook inspect --hwp PATH` 출력의 `catalogEntry.source`를 그대로 씁니다.
