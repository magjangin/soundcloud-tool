# SoundCloud Batch Suite (`soundcloud tool`)

<div align="center">

<img src="soundcloud%20tool/Assets/icon.png" width="128" height="128" alt="SoundCloud Batch Suite Icon" />
<br/><br/>

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-12.2.2-8B5CF6?logo=avalonia&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
![Version](https://img.shields.io/badge/Version-1.1.0-FF5500)

<p>
  <strong>사운드클라우드 트랙·플레이리스트·앨범 링크 하나로 음원(MP3·M4A), 고해상도 아트워크(JPG), 메타데이터(TXT)를 일괄 저장하는 3-in-1 다운로더</strong>
</p>

</div>

---

## ✨ 주요 기능

- ⚡ **3-in-1 일괄 저장**: 한 번의 링크 입력으로 `.mp3`(또는 `.m4a`) 음원, `_artwork.jpg` (`t500x500`) 고해상도 커버 이미지, `_info.txt` 상세 메타데이터를 자동 저장합니다.
- 🚀 **병렬 처리 & 네트워크 최적화**:
  - 단일 공유 `HttpClient`(`SocketsHttpHandler`) 및 URL/아트워크 메모리 캐싱으로 프리뷰 후 다운로드 시 중복 API·이미지 요청을 생략합니다.
  - 개별 트랙의 아트워크·메타데이터·음원 다운로드를 동시 처리하고, 플레이리스트는 최대 4곡 병렬 다운로드(`Parallel.ForEachAsync`)로 속도를 높였습니다.
  - 4KB 청크 진행률 스로틀링(`ThrottledProgress`)과 `ConfigureAwait(false)`로 대용량 다운로드 중에도 UI 프리징 없이 동작합니다.
- 🛡️ **안전한 파일 저장 & 작업 취소**:
  - `.part` 임시 파일 다운로드 후 원자적 이동으로 손상된 음원 파일 생성을 방지하고, 실행 중 언제든 `[⏹ 작업 취소]`로 중단할 수 있습니다.
  - 동명 트랙 충돌 방지(`_{track.Id}`), Windows 예약 파일명 보호, `Bitmap` 메모리 누수 방지 처리를 적용했습니다.
- 🎨 **3D 전용 앱 아이콘 & Dark 테마 통일**:
  - 커스텀 3D 앱 아이콘(`icon.png` / 멀티 해상도 `icon.ico`) 적용 및 URL 입력창 `Enter` 키 분석을 지원합니다.

---

## 🛠️ 기술 스택

- **Framework**: [.NET 10.0](https://dotnet.microsoft.com/)
- **UI**: [Avalonia UI 12.2.2](https://avaloniaui.net/) + [CommunityToolkit.Mvvm 8.4.2](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/)
- **SoundCloud Client**: [SoundCloudExplode 1.6.7](https://github.com/jerry08/SoundCloudExplode)

---

## 🚀 빌드 및 실행

```powershell
# 실행
dotnet run --project "soundcloud tool/soundcloud tool.csproj"

# Release 빌드
dotnet build "soundcloud tool/soundcloud tool.csproj" -c Release

# 단독 실행 파일(Single-File Self-Contained EXE) 패키징
dotnet publish "soundcloud tool/soundcloud tool.csproj" -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:PublishReadyToRun=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o publish
```

자세한 아키텍처와 병목 개선 기록은 [AGENTS.md](AGENTS.md)를 참고하세요.
