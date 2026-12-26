# 아키텍처 · 설계 의도 · 핵심 파일 구성

## 1. 프로젝트 개요 & 타깃 환경
- **프로젝트명:** SoundCloud Batch Suite (`soundcloud tool`)
- **목적:** SoundCloud 트랙·플레이리스트·앨범 URL을 입력받아 **음원(`.mp3`/`.m4a`) + 고해상도 아트워크(`_artwork.jpg`) + 메타데이터(`_info.txt`)** 3종을 일괄 저장하는 Avalonia UI 데스크톱 애플리케이션.
- **기술 스택 및 버전:**
  - 런타임: `.NET 10.0` (`net10.0`, `win-x64`)
  - UI 프레임워크: `Avalonia` / `Avalonia.Desktop` / `Avalonia.Themes.Fluent` / `Avalonia.Fonts.Inter` `12.2.2`
  - MVVM: `CommunityToolkit.Mvvm` `8.4.2` (Compiled Bindings 기본 활성화)
  - SoundCloud API 클라이언트: `SoundCloudExplode` `1.6.7`
  - 앱 버전: `1.2.0`

---

## 2. 설계 의도 & 파이프라인 Rationale
1. **3-in-1 일괄 추출 파이프라인**:
   - 한 번의 링크 분석·다운로드로 오프라인 보관 및 2차 작업(리듬게임 커스텀 차트 제작, 영상 편집 등)에 필요한 음원·500x500 아트워크·메타데이터 텍스트를 함께 확보합니다.
2. **단일 공유 `HttpClient` + `SoundCloudClient(SharedHttpClient)`**:
   - `SocketsHttpHandler`(`PooledConnectionLifetime = 10분`, `AutomaticDecompression = All`, `MaxConnectionsPerServer = 8`)를 정적 인스턴스로 공유하여 TLS 핸드셰이크 재사용 및 리다이렉트/소켓 고갈을 방지합니다.
3. **원자적 음원 저장 (`.part` 임시 파일 → `File.Move`)**:
   - 다운로드 도중 네트워크 오류나 사용자 취소가 발생하더라도 깨진 음원 파일이 대상 경로에 남지 않도록 임시 `.part` 파일에 기록한 뒤 완료 시 `File.Move(..., overwrite: true)`로 교체하고, 실패·취소 시 `.part` 파일을 즉시 삭제합니다.
4. **Windows 파일시스템 안전성 (`SanitizeFileName`)**:
   - `SearchValues<char>` + `stackalloc`/`ArrayPool<char>` 기반으로 금지 문자를 `_`로 치환하고, 끝 공백·마침표를 제거하며, Windows 예약 장치 이름(`CON`, `PRN`, `AUX`, `NUL`, `CONIN$`, `CONOUT$`, `COM1`~`COM9`, `LPT1`~`LPT9`)에는 선행 `_`를 붙여 파일 생성 예외를 차단합니다.

---

## 3. 핵심 파일 구성
- `soundcloud tool/soundcloud tool.csproj`: 프로젝트 정의, `Assets\icon.ico` 앱 아이콘, Single-File Self-Contained Release 설정
- `soundcloud tool/Models/TrackInfoModel.cs`: 트랙/플레이리스트 메타데이터 모델 및 `DurationFormatted` 표시 속성
- `soundcloud tool/Services/SoundCloudService.cs`: 스레드 안전 초기화, URL·아트워크 캐싱, 병렬 다운로드, 원자적 파일 저장, 제로 정규식 파일명 정제
- `soundcloud tool/ViewModels/MainWindowViewModel.cs`: 분석/다운로드/취소/폴더 열기 커맨드, `Bitmap`·`CancellationTokenSource` 수명 관리
- `soundcloud tool/MainWindow.axaml` / `MainWindow.axaml.cs`: UI 레이아웃, 아이콘 바인딩, 폴더 선택 예외 가드, 창 종료 시 ViewModel 정리
- `soundcloud tool/App.axaml` / `App.axaml.cs` / `Program.cs`: Dark 테마 설정 및 데스크톱 진입점
- `soundcloud tool/Assets/icon.png` / `icon.ico`: 3D 앱 아이콘 (PNG 512x512 및 멀티 해상도 ICO 16~256px)
