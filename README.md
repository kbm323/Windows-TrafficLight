# Windows TrafficLight

Windows 창 오른쪽의 최소화·최대화·닫기 버튼에 색이 있는 원형 버튼을 표시합니다. 기본 순서는 **노랑 최소화 · 초록 최대화/복원 · 빨강 닫기**입니다. 이 브랜치의 버전은 **1.0.11**입니다. [최신 실행 파일](https://github.com/kbm323/Windows-TrafficLight/releases/latest)

## 앱에서 업데이트

1. 1.0.4 이상에서는 트레이 아이콘을 우클릭하고 **업데이트 확인**을 선택합니다. 그보다 이전 버전이라면 GitHub에서 새 실행 파일을 내려받으세요.
2. 새 버전이 있으면 다운로드와 재시작을 확인합니다. Windows TrafficLight가 다운로드의 SHA-256과 버전을 확인한 뒤 현재 실행 파일을 교체하고 다시 시작합니다.
3. 현재 실행 중인 버전은 트레이의 **정보** 메뉴에서 확인할 수 있습니다.

업데이트는 메뉴를 눌렀을 때 확인합니다. 기존 설정과 자동 시작 경로는 그대로 사용합니다. 교체한 실행 파일을 시작하지 못하면 이전 파일을 복원합니다.

## 기존 기능

- 카카오톡 메인 창과 같은 제목 표시줄을 사용하는 별도 대화창에 원형 버튼을 자동으로 표시합니다. Chrome의 PiP 영상 창은 자체 컨트롤을 사용합니다.
- 초록 버튼을 누르면 창 이미지와 원형 버튼이 함께 확대되거나 축소됩니다. Windows의 애니메이션 설정이 꺼져 있거나 창 이미지를 얻을 수 없는 경우 Windows의 최대화·복원을 사용합니다.
- 최대화·복원하는 동안 덮개의 배경색을 유지하고, 전환이 끝난 뒤 제목 표시줄에서 색을 다시 읽습니다.
- 다른 창을 선택하거나 버튼을 눌러도 사용 가능한 버튼의 원 색을 유지합니다. 누르는 동안 테두리로 입력을 표시합니다.
- 최대화된 탐색기의 실제 버튼 영역을 덮습니다. 창을 최대화하거나 복원할 때 확인했던 위치를 재사용해 버튼을 더 빨리 옮깁니다.
- Chrome과 ChatGPT에서 앱의 화면에 가려지지 않도록 별도의 오버레이에 버튼을 표시합니다. 창을 드래그하는 동안 배치 직전에 최신 창 좌표를 확인합니다.
- Chrome의 첫 버튼 탐색이 실패하면 짧게 기다렸다가 다시 확인합니다. 일반창으로 복원한 Chrome을 화면 가장자리로 옮겨도 확인한 버튼 위치를 유지합니다.
- ChatGPT가 최대화되면서 표준 제목 표시줄 스타일을 지우는 경우에도 실제 버튼 세 개의 위치를 확인할 수 있으면 오버레이를 표시합니다.
- 한국어와 영어를 선택할 수 있습니다. 버튼 지름, 간격, 위치, 순서, 앱별 허용·제외를 설정할 수 있습니다.

## Windows x64 빌드

.NET 10 SDK가 필요합니다. 이 브랜치를 내려받은 폴더에서 PowerShell을 열고 다음을 실행하세요.

```powershell
dotnet publish .\TrafficLight.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o .\publish
```

`publish` 폴더에 `WindowsTrafficLight.exe`가 만들어집니다. 실행 파일에 .NET 런타임이 포함됩니다. 자체 점검을 실행하면 종료 코드 0이 성공입니다.

```powershell
(Start-Process .\publish\WindowsTrafficLight.exe -ArgumentList '--self-check' -Wait -PassThru).ExitCode
```

## 실행과 복구

1. 이전 작업판이 켜져 있다면 트레이에서 종료합니다. 기존 TrafficLight와 다른 폴더에서 새 실행 파일을 일반 권한으로 실행합니다.
2. 트레이의 세 점 아이콘을 우클릭해 **설정**을 엽니다. 영어로 보이면 **Settings → General → Language → 한국어 → 저장**을 선택합니다. Windows 자동 시작은 처음에는 꺼져 있습니다.
3. 원본 TrafficLight와 함께 실행하면 원본이 이미 버튼을 덮는 창에서 우선합니다. 새 디자인을 비교하려면 원본을 트레이에서 잠시 일시 중지하세요. SwitchMac은 계속 실행해도 됩니다.
4. 복구하려면 트레이에서 **종료**를 누릅니다. Windows 자동 시작을 켰다면 종료 전에 끄세요. 일시 중지한 원본은 트레이에서 다시 활성화할 수 있습니다.

기존 사용자 설정과 자동 시작 항목은 이어서 사용합니다. SwitchMac에서 앱을 시작하도록 연결해 뒀다면 실행 파일을 새 위치로 옮길 때 경로도 확인하세요.

## 디자인과 앱별 적용

| 프리셋 | 원 지름 | 가장자리 간격 | 중심 간 거리 | 순서 |
| --- | ---: | ---: | ---: | --- |
| Windhawk 참고 | 14 px | 13 px | 27 px | 최소화 · 최대화 · 닫기 |
| 넓은 간격 | 14 px | 20 px | 34 px | 최소화 · 최대화 · 닫기 |
| 원본 간격 및 순서 | 14 px | 8 px | 22 px | 닫기 · 최소화 · 최대화 |

수치는 100% 배율 기준입니다. **중심 간 거리 = 원 지름 + 가장자리 간격**입니다. 양수 위치 값은 원 그룹을 오른쪽이나 아래쪽으로 옮깁니다. 미리보기에는 변경이 즉시 표시되고, 실제 창에는 저장한 뒤 반영됩니다.

Windhawk의 `Tighten button spacing 20`은 기본 버튼 슬롯을 겹치는 양입니다. 기본 중심 간 27 px는 이 동작을 참고한 근사치입니다. [Windhawk 구현](https://github.com/ramensoftware/windhawk-mods/blob/main/mods/caption-buttons-customizer.wh.cpp)

**앱별 적용**에서는 `chrome.exe`나 `ChatGPT.exe` 같은 파일 이름을 쉼표 또는 줄바꿈으로 구분합니다. 허용 목록에 있는 앱에만 적용할 수 있으며, 제외 목록이 우선합니다.

## 검증 범위

Windows 11에서 Chrome과 ChatGPT의 원형 버튼이 실제 화면에 그려지는 것을 확인했습니다. 기존 검증에는 ChatGPT 최대화·복원, Chrome 전체화면에서 오버레이 숨김, 한국어·영어 전환이 포함됩니다. 서로 다른 DPI의 모니터 간 이동과 게임·관리자 창은 아직 실측하지 않았습니다.

## 원저작자

원저작자는 **© 2026 PedroRuedas**입니다. 기준 원본 커밋은 `6c9eeed18701f26109ba8da40ea36790cf507bdf`입니다. 원본에는 별도 라이선스 파일이나 수정판의 재배포 허락 문구가 확인되지 않았습니다. [원본 Windows TrafficLight](https://github.com/PedroRuedas/Windows-TrafficLight/tree/6c9eeed18701f26109ba8da40ea36790cf507bdf)
