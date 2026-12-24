# 환경 · 빌드 · 주의사항 (Gotchas)

## 1. 주의사항 및 Gotchas
- **`SoundCloudExplode` 플레이리스트 `populateAllTracks: false` 동작**:
  - `populateAllTracks: false`일 때 `playlist.Tracks` 목록에는 전체 트랙 스텁(ID 등)이 들어있지만 각 트랙의 스트림 `Media.Transcodings` 등 상세 필드는 비어 있을 수 있으므로, 프리뷰 개수/제목 표시 용도로만 사용하고 실제 다운로드 시에는 `populateAllTracks: true`로 1회 풀 로드해야 합니다.
- **대부분의 곡은 mp3 직접 주소가 없다 (2026-12-24 확인, v1.2.0에서 고침)**:
  - SoundCloud가 `progressive` 스트림을 거의 없앴다. 확인한 14곡 중 13곡이 조각 스트림(HLS, AAC 160k/96k)만 내려줬다.
  - `SoundCloudExplode`(1.6.6·1.6.7 모두)의 `DownloadAsync`는 직접 주소가 없으면 **예외도 파일도 없이 끝난다.** 그래서 v1.1.0은 음원을 저장하지 못하고도 "✅ 다운로드 완료!"라고 표시했다.
  - 지금은 `DownloadHlsAsync`가 `track_authorization`을 붙여 재생 목록을 받고, 앞머리(`EXT-X-MAP`)와 조각을 순서대로 이어 `.m4a`로 저장한다(다시 압축하지 않음). 암호화된 목록(`EXT-X-KEY`)은 풀지 않고 안 된다고 알린다.
  - `abr_sq`(`audio/mpegurl`) 스트림은 주소를 물으면 404라 고르지 않는다.
  - 확인: 도구 코드로 mp3 곡 1개, HLS 곡 2개를 받아 길이가 곡 정보와 맞고 ffmpeg 전체 해독 오류가 0건이었다.
- **릴리즈 단일 EXE 배포 시 PDB 제외**:
  - `Release` 구성에서는 `DebugType=none`, `DebugSymbols=false`로 빌드해 불필요한 `.pdb` 파일 생성을 막습니다.

---

## 2. 빌드 및 단일 EXE 패키징

```powershell
# 디버그 / 릴리즈 빌드
dotnet build "soundcloud tool/soundcloud tool.csproj" -c Release

# 단독 실행 Self-Contained Single-File EXE 배포 (publish\soundcloud tool.exe)
dotnet publish "soundcloud tool/soundcloud tool.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o publish
```
