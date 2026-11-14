# SoundCloud Batch Suite (`soundcloud tool`) 인수인계 문서 (`AGENTS.md`)

## 1. 프로젝트 개요 & 타깃 환경
- **프로젝트명:** SoundCloud Batch Suite (`soundcloud tool`)
- **목적:** SoundCloud 트랙·플레이리스트·앨범 URL을 입력받아 **음원(`.mp3`) + 고해상도 아트워크(`_artwork.jpg`) + 메타데이터(`_info.txt`)** 3종을 일괄 저장하는 Avalonia UI 데스크톱 애플리케이션.
- **기술 스택 및 버전:**
  - 런타임: `.NET 10.0` (`net10.0`, `win-x64`)
  - UI 프레임워크: `Avalonia` / `Avalonia.Desktop` / `Avalonia.Themes.Fluent` / `Avalonia.Fonts.Inter` `12.0.5`
  - MVVM: `CommunityToolkit.Mvvm` `8.4.2` (Compiled Bindings 기본 활성화)
  - SoundCloud API 클라이언트: `SoundCloudExplode` `1.6.6`
  - 앱 버전: `1.1.0`

---

## 2. 설계 의도 & 파이프라인 Rationale
1. **3-in-1 일괄 추출 파이프라인**:
   - 한 번의 링크 분석·다운로드로 오프라인 보관 및 2차 작업(리듬게임 커스텀 차트 제작, 영상 편집 등)에 필요한 MP3·500x500 아트워크·메타데이터 텍스트를 함께 확보합니다.
2. **단일 공유 `HttpClient` + `SoundCloudClient(SharedHttpClient)`**:
   - `SocketsHttpHandler`(`PooledConnectionLifetime = 10분`, `AutomaticDecompression = All`, `MaxConnectionsPerServer = 8`)를 정적 인스턴스로 공유하여 TLS 핸드셰이크 재사용 및 리다이렉트/소켓 고갈을 방지합니다.
3. **원자적 음원 저장 (`.part` 임시 파일 → `File.Move`)**:
   - 다운로드 도중 네트워크 오류나 사용자 취소가 발생하더라도 깨진 `.mp3` 파일이 대상 경로에 남지 않도록 임시 `.part` 파일에 기록한 뒤 완료 시 `File.Move(..., overwrite: true)`로 교체하고, 실패·취소 시 `.part` 파일을 즉시 삭제합니다.
4. **Windows 파일시스템 안전성 (`SanitizeFileName`)**:
   - `SearchValues<char>` + `stackalloc`/`ArrayPool<char>` 기반으로 금지 문자를 `_`로 치환하고, 끝 공백·마침표를 제거하며, Windows 예약 장치 이름(`CON`, `PRN`, `AUX`, `NUL`, `COM1`~`COM9`, `LPT1`~`LPT9`)에는 선행 `_`를 붙여 파일 생성 예외를 차단합니다.

---

## 3. 병목 개선 및 구조 리팩토링 내역

1. **중복 `/resolve` 및 `/tracks` HTTP 왕복 제거**:
   - 기존에는 `GetInfoAsync`에서 `GetUrlKindAsync` 호출 후 `Playlists.GetAsync(url, true)`를 다시 호출해 프리뷰 단계에서도 전체 50곡 단위 배치(`/tracks?ids=...`)를 모두 가져왔고, `BatchDownloadAsync`에서 이를 처음부터 다시 조회했습니다.
   - 개선: `GetInfoAsync`는 `populateAllTracks: false`로 최소 메타데이터만 조회하고, URL별 `ResolvedInfoCache`(종류/트랙/플레이리스트)와 `_artworkCache`(`ConcurrentDictionary`, 최대 64개)를 유지해 프리뷰 → 다운로드 및 동일 앨범 내 공용 아트워크 재요청을 생략합니다.
2. **트랙 내부 3종 I/O 병렬화 + 플레이리스트 제한 병렬 다운로드**:
   - `DownloadSingleTrackAsync`에서 아트워크·메타데이터·MP3 다운로드를 `Task.WhenAll`로 동시 실행합니다.
   - 플레이리스트는 순차 `for` 루프 대신 `Parallel.ForEachAsync(..., MaxDegreeOfParallelism = 4)`로 병렬 다운로드하며, 실행 전 `BuildUniqueWorkItems`로 동명 트랙에 `_{track.Id}` 접미사를 부여해 파일 충돌을 원천 방지합니다.
3. **UI 스레드 차단 및 진행률 홍수 방지**:
   - `SoundCloudService`의 모든 `await`에 `ConfigureAwait(false)`를 적용했습니다.
   - `SoundCloudClient.DownloadAsync`는 4KB 청크마다 진행률을 보고하므로, `ThrottledProgress`로 1%(0.01) 단위 또는 완료 시점에만 UI `IProgress<double>`로 전달해 `SynchronizationContext.Post` 과부하를 제거했습니다.
   - 상태 메시지도 `Action<string>` 직접 대입 대신 `IProgress<string>`으로 전환해 병렬 작업자 스레드에서도 UI 스레드로 안전하게 마샬링됩니다.
4. **네이티브 `Bitmap` 메모리 누수 수정 & 작업 취소 지원**:
   - `MainWindowViewModel`이 `IDisposable`을 구현하며, `ArtworkImage` 교체·재분석·창 종료 시 이전 `Avalonia.Media.Imaging.Bitmap`을 안전하게 `Dispose()`합니다.
   - `CancellationTokenSource`와 `CancelCommand`(`⏹ 작업 취소` 버튼) 및 URL 입력창 `Enter` 키 바인딩을 추가하고, `App.axaml` 테마를 어두운 UI 팔레트(`#18181B`)에 맞춰 `RequestedThemeVariant="Dark"`로 통일했습니다.

---

## 4. 핵심 파일 구성
- `soundcloud tool/soundcloud tool.csproj`: 프로젝트 정의, `Assets\icon.ico` 앱 아이콘, Single-File Self-Contained Release 설정
- `soundcloud tool/Models/TrackInfoModel.cs`: 트랙/플레이리스트 메타데이터 모델 및 `DurationFormatted` 표시 속성
- `soundcloud tool/Services/SoundCloudService.cs`: 스레드 안전 초기화, URL·아트워크 캐싱, 병렬 다운로드, 원자적 파일 저장, 제로 정규식 파일명 정제
- `soundcloud tool/ViewModels/MainWindowViewModel.cs`: 분석/다운로드/취소/폴더 열기 커맨드, `Bitmap`·`CancellationTokenSource` 수명 관리
- `soundcloud tool/MainWindow.axaml` / `MainWindow.axaml.cs`: UI 레이아웃, 아이콘 바인딩, 폴더 선택 예외 가드, 창 종료 시 ViewModel 정리
- `soundcloud tool/App.axaml` / `App.axaml.cs` / `Program.cs`: Dark 테마 설정 및 데스크톱 진입점
- `soundcloud tool/Assets/icon.png` / `icon.ico`: 3D 앱 아이콘 (PNG 512x512 및 멀티 해상도 ICO 16~256px)

---

## 5. 주의사항 및 Gotchas
- **`SoundCloudExplode` 플레이리스트 `populateAllTracks: false` 동작**:
  - `populateAllTracks: false`일 때 `playlist.Tracks` 목록에는 전체 트랙 스텁(ID 등)이 들어있지만 각 트랙의 스트림 `Media.Transcodings` 등 상세 필드는 비어 있을 수 있으므로, 프리뷰 개수/제목 표시 용도로만 사용하고 실제 다운로드 시에는 `populateAllTracks: true`로 1회 풀 로드해야 합니다.
- **릴리즈 단일 EXE 배포 시 PDB 제외**:
  - `Release` 구성에서는 `DebugType=none`, `DebugSymbols=false`로 빌드해 불필요한 `.pdb` 파일 생성을 막습니다.

---

## 6. 빌드 및 단일 EXE 패키징

```powershell
# 디버그 / 릴리즈 빌드
dotnet build "soundcloud tool/soundcloud tool.csproj" -c Release

# 단독 실행 Self-Contained Single-File EXE 배포 (publish\soundcloud tool.exe)
dotnet publish "soundcloud tool/soundcloud tool.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o publish
```
