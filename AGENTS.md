# SoundCloud Batch Suite (`soundcloud tool`) (AGENTS.md)

SoundCloud 트랙·플레이리스트·앨범 URL에서 음원(`.mp3` 또는 `.m4a`)·500x500 아트워크(`_artwork.jpg`)·메타데이터(`_info.txt`) 3종을 일괄 저장하는 Avalonia 데스크톱 앱(`v1.2.0`)입니다.
런타임은 `.NET 10.0`(`net10.0`, `win-x64`)이며, `Avalonia` `12.2.2`, `CommunityToolkit.Mvvm` `8.4.2`(Compiled Bindings), `SoundCloudExplode` `1.6.7`을 사용합니다.
주요 진입점과 서비스는 `soundcloud tool/Program.cs`, `ViewModels/MainWindowViewModel.cs`, `Services/SoundCloudService.cs`에 위치합니다.

## 핵심 불변 규칙 (Always-On Invariants)

1. **단일 공유 HTTP 클라이언트:** `SocketsHttpHandler` 기반 정적 `SharedHttpClient`를 `SoundCloudClient`에 공유해 TLS 핸드셰이크 재사용 및 소켓 고갈을 방지합니다.
2. **원자적 음원 저장:** 다운로드는 임시 `.part` 파일에 기록한 뒤 완료 시 `File.Move(..., overwrite: true)`로 교체하며, 실패·취소 시 `.part` 파일을 즉시 삭제합니다. **파일이 만들어지지 않았으면 성공으로 표시하지 않습니다.** mp3 직접 주소가 없는 곡(대부분)은 `DownloadHlsAsync`가 조각 스트림(HLS)을 이어 받아 `.m4a`로 저장합니다.
3. **Windows 파일명 정제:** `SanitizeFileName`은 금지 문자를 `_`로 치환하고 끝 공백·마침표를 제거하며, 예약 장치 이름(`CON`~`LPT9`, `CONIN$`, `CONOUT$`)에는 선행 `_`를 붙입니다.
4. **프리뷰 vs 풀 로드 구분:** `populateAllTracks: false`는 프리뷰 개수/제목 표시 전용이며, 실제 다운로드 시에는 `populateAllTracks: true`로 1회 풀 로드합니다.
5. **캐시 및 제한 병렬화:** `ResolvedInfoCache`·`_artworkCache`(최대 64개)를 유지하고, 트랙 내부 3종 I/O는 `Task.WhenAll`, 플레이리스트는 `MaxDegreeOfParallelism = 4` 및 `_{track.Id}` 충돌 방지를 적용합니다.
6. **UI 스레드 안전 & 누수 차단:** 서비스 `await`에는 `ConfigureAwait(false)`, 진행률은 `ThrottledProgress` 1% 스로틀 + `IProgress<string>`을 쓰며, `ArtworkImage` 교체·종료 시 이전 `Bitmap`을 `Dispose()`합니다.

## 빌드 · 테스트 · 실행

- **대상 프로젝트:** `soundcloud tool/soundcloud tool.csproj`
- **단일 EXE 배포 경로:** `publish\soundcloud tool.exe` (`DebugType=none`, `DebugSymbols=false`로 `.pdb` 제외)

```powershell
# 단위 시험 (네트워크 안 씀: 재생 목록 해석·음질 고르기)
dotnet test "soundcloud tool.slnx" -c Release

# 디버그 / 릴리즈 빌드
dotnet build "soundcloud tool/soundcloud tool.csproj" -c Release

# 단독 실행 Self-Contained Single-File EXE 배포 (publish\soundcloud tool.exe)
dotnet publish "soundcloud tool/soundcloud tool.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o publish
```

## 상세 문서 라우팅 (docs/handover/)

| 문서 | 내용 |
| --- | --- |
| [architecture-and-rationale.md](docs/handover/architecture-and-rationale.md) | 기술 스택·버전, 3-in-1 설계 의도, 파일명 정제, 핵심 파일 구성 |
| [performance-and-refactoring.md](docs/handover/performance-and-refactoring.md) | HTTP 캐싱, 병렬 다운로드, 진행률 스로틀링, Bitmap 누수·취소 리팩토링 |
| [environment-build-and-gotchas.md](docs/handover/environment-build-and-gotchas.md) | `populateAllTracks` 주의사항, Release PDB 제외, 단일 EXE 패키징 |
| [README.md](README.md) | 저장소 기본 안내 문서 |

## 취소와 시간 초과 구분 (2026-12-24)

- `HttpClient`의 응답 시간 초과도 `OperationCanceledException`(`TaskCanceledException`)으로 온다. 그대로 잡으면 사용자가 누르지도 않은 "취소"로 알리게 된다.
- 그래서 취소는 `catch (OperationCanceledException) when (토큰.IsCancellationRequested)`로만 잡고, 나머지는 일반 `catch`에서 `ErrorText.Of(ex)`로 알린다(`Services/ErrorText.cs`).
- 여러 곡을 받을 때 한 곡의 시간 초과가 전체를 멈추지 않는다.

## UI/수명주기 보강 (2026-12-31)

- `MainWindowViewModel`: `_disposed`를 `volatile`로 선언하고 `BeginOperation`/`EndOperation`/`Cancel`/`Dispose`에서 `Interlocked`·`SafeCancel`을 사용해 취소/해제 경합(`ObjectDisposedException`)을 차단.
