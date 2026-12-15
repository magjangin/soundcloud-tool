# 환경 · 빌드 · 주의사항 (Gotchas)

## 1. 주의사항 및 Gotchas
- **`SoundCloudExplode` 플레이리스트 `populateAllTracks: false` 동작**:
  - `populateAllTracks: false`일 때 `playlist.Tracks` 목록에는 전체 트랙 스텁(ID 등)이 들어있지만 각 트랙의 스트림 `Media.Transcodings` 등 상세 필드는 비어 있을 수 있으므로, 프리뷰 개수/제목 표시 용도로만 사용하고 실제 다운로드 시에는 `populateAllTracks: true`로 1회 풀 로드해야 합니다.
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
