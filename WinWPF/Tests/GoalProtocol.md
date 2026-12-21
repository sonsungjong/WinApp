# 목표 작업 점검

WinWPF 폴더에서 실행한다. 아래 명령은 화면, 계정, 모델, Office를 사용하지 않는다.

```powershell
$dll = '.\obj\GoalBuild\out\WinWPF.dll'
dotnet $dll --goal-offline-test
dotnet $dll --goal-prompt '첫 페이지의 모든 신청서를 열어 요청 내용을 순서대로 엑셀에 정리해 줘'
dotnet $dll --goal-prompt '신청서 목록만 보여 줘'
```

`--goal-prompt`는 실제 첫 단계와 같은 규칙과 직렬화 방식으로 합성 대화의 프롬프트를 출력한다. 별도 VLM에 이 출력을 이미지 없이 전달하고 응답 JSON을 `dotnet $dll --goal-parse`의 표준 입력으로 보내면 실제 파서가 `route`, `action`, `output`을 출력한다. 첫 단계에서 일반 작업을 선택해도 화면을 본 뒤 목표를 시작할 수 있다.

## 응답 규약

한 번에 한 줄의 JSON 객체를 보낸다. 일반 응답에서는 `goal`을 생략한다. 아래는 요청과 관찰에 따라 각각 따로 보낼 응답 예시다. 실제 창 및 모니터 ID와 좌표는 최신 관찰에서 가져온다.

```jsonl
{"text":"범위를 확인합니다.","action":"requestScreens","goal":{"op":"start","scope":"신청서 첫 페이지 순서대로","criteria":"전 항목 상세 확인 후 표 대조","plan":"목록 수집 후 한 건씩 확인","detail":true,"output":"excel","headers":["항목","요약"]}}
{"text":"목록 첫 부분을 확인했습니다.","action":"none","page":"signedIn","goal":{"op":"scan","items":[{"id":1,"label":"신청 A"}],"total":2}}
{"text":"같은 페이지 아래를 확인합니다.","action":"down","target":"win9","page":"signedIn"}
{"text":"페이지 끝을 확인했습니다.","action":"none","page":"signedIn","goal":{"op":"scan","items":[{"id":2,"label":"신청 A"}],"total":2,"end":true,"evidence":"하단 2건 표시"}}
{"text":"첫 항목을 엽니다.","action":"clickPoint","name":"첫 항목","target":"win9","display":"DISPLAY8","x":0.4,"y":0.3,"page":"signedIn","goal":{"op":"open","id":1}}
{"text":"첫 항목을 확인했습니다.","action":"none","page":"signedIn","goal":{"op":"result","id":1,"cells":["신청 A","방문 일정 변경"],"evidence":"상세 요청란 확인"}}
```

등록 사이트에서는 기존 `inspectDisplay`와 주소 검증을 거친다. 이동과 스크롤은 별도 응답으로 실행한다. `history.goal.next`를 따라 다음 항목을 처리한다. `partial`은 현재 `id`와 `note`, `plan`은 수정한 `plan`을 받는다. `blocked`는 미완료로 멈추고 새 지시의 `resume`으로 이어 간다. `cancel`은 상태를 지운다. 공유 종료 시 모두 초기화된다.

마지막 행을 받으면 호스트가 사이트 제어를 끝내고 `WorkTools.ExportGoalTable(string[] headers, string[][] rows, Func<bool> valid, CancellationToken ct)`를 한 번 호출한다. 모든 셀을 대조한 뒤 반환된 영수증만 성공으로 표시한다. 모델은 원문이나 최종 표를 다시 보내지 않는다. `report`와 `task`는 머리글 없이 항목별 문자열 하나를 `cells`에 넣고, 전체 확인 후 `{"op":"finish","evidence":"최종 확인 근거"}`를 `goal`로 보낸다.

## 규칙 편집과 실제 모델 시험

- 일반 사용자는 모드를 선택하지 않는다. 앱은 매 지시를 시작할 때 프로젝트 폴더의 rules.json, 배포 폴더의 사본(프로젝트 파일이 없을 때), 내장 기본값 순으로 읽는다. 변경은 다음 지시부터 적용된다. 잘못된 형식의 파일은 내장 기본값으로 대체한다.
- routing: 모델이 일반 작업 또는 목표 작업을 고를 기준. execution: 목표를 선택한 뒤에만 적용할 실행 지침. stallSteps: 목록 추가·범위 확정·항목 완료가 없는 상태로 연속 관찰할 수 있는 횟수다. 전체 작업의 단계 수가 아니다. 규칙 파일은 공통 지침이며 계정·업무 본문·작업 이력 저장소가 아니다.
- 마지막 동작의 purpose가 navigation이면 다음 항목을 열었다는 뜻이 아니다. 열린 항목은 openedItemId로 구분한다. 목록이 비었다는 직접적인 화면 증거가 있고 items=[], total=0, end=true인 경우에만 빈 목록으로 마친다.
- Excel은 저장 경로를 임의로 선택하지 않고 새 통합문서를 열어 둔다. 화면 안의 요약이 정확한지는 모델이 판단하고, 행 수·순서·셀 값은 앱이 대조한다. 공유를 종료하거나 앱을 재시작하면 작업 상태를 잃는다.
- 아래 선택 시험만 실제 모델(호출 비용 발생)이나 Excel을 사용한다. WinWPF 폴더에서 실행한다. 실제 사용자 모니터·계정·메일함에 접근하지 않으며, 마우스 전송은 모의 처리하고 좌표를 검증한다. full은 합성 화면으로 VLM을 호출하고 테스트 전용 비표시 Excel 통합문서를 열어 대조한 뒤 저장하지 않고 닫는다.

~~~powershell
dotnet build WinWPF.csproj -c Release -p:Platform=x64 -p:DefineConstants=GOAL_VLM_TESTS -p:StartupObject=WinWPF.Tests.CheckGoals -p:IntermediateOutputPath=obj\Proof\vlmtmp\ -p:OutputPath=obj\Proof\vlm\
dotnet .\obj\Proof\vlm\WinWPF.dll route
dotnet .\obj\Proof\vlm\WinWPF.dll full

dotnet build WinWPF.csproj -c Release -p:Platform=x64 -p:DefineConstants=GOAL_TABLE_TESTS -p:StartupObject=WinWPF.Tests.TableProof -p:IntermediateOutputPath=obj\Proof\tabletmp\ -p:OutputPath=obj\Proof\table\
dotnet .\obj\Proof\table\WinWPF.dll
~~~
