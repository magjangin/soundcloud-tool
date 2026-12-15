# 병목 개선 및 구조 리팩토링 내역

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
