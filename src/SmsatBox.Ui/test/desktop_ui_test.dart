import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:smsatbox/desktop_host.dart';
import 'package:smsatbox/main.dart';

void main() {
  testWidgets('desktop sidebar opens local records and device tools', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1250, 780);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final host = _FakeHost();

    await tester.pumpWidget(
      SmsatDesktop(
        request: host.request,
        pollInterval: null,
        autoConnect: false,
      ),
    );
    await tester.pumpAndSettle();
    expect(find.byType(NavigationSidebar), findsOneWidget);
    expect(find.text('快递验证码 2486'), findsOneWidget);

    await tester.tap(find.text('仓库'));
    await tester.pumpAndSettle();
    expect(find.text('验证码 2486'), findsOneWidget);
    await tester.tap(find.text('关闭'));
    await tester.pumpAndSettle();
    expect(
      host.calls.any((entry) => entry.$1 == 'markRead' && entry.$2['id'] == 42),
      isTrue,
    );

    await _switchPage(tester, '来电');
    expect(find.textContaining('未接来电'), findsOneWidget);
    await tester.tap(find.text('仅未接'));
    await tester.pumpAndSettle();
    expect(
      host.calls.any(
        (entry) => entry.$1 == 'calls' && entry.$2['missedOnly'] == true,
      ),
      isTrue,
    );

    await _switchPage(tester, '通讯录');
    expect(find.text('测试联系人'), findsOneWidget);
    await _switchPage(tester, '设备');
    expect(find.text('未找到模组串口'), findsOneWidget);
    await _switchPage(tester, 'eSIM');
    await tester.tap(find.text('检测 eSIM'));
    await tester.pumpAndSettle();
    expect(find.text('设备未连接，无法检测 eSIM'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('settings sends changes to the host and compares releases', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(1100, 800);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    final host = _FakeHost();
    await tester.pumpWidget(
      SmsatDesktop(
        request: host.request,
        pollInterval: null,
        autoConnect: false,
      ),
    );
    await tester.pumpAndSettle();
    await _switchPage(tester, '设置');
    await tester.tap(find.text('外观'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), '实验室桌面端');
    await tester.tap(find.text('深色'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('保存'));
    await tester.pumpAndSettle();
    expect(
      host.calls.any(
        (entry) =>
            entry.$1 == 'saveGeneral' &&
            entry.$2['deviceName'] == '实验室桌面端' &&
            entry.$2['themeMode'] == 1,
      ),
      isTrue,
    );
    expect(find.text('实验室桌面端'), findsOneWidget);

    final update = find.text('检查更新');
    await tester.scrollUntilVisible(
      update,
      280,
      scrollable: find
          .descendant(
            of: find.byKey(const PageStorageKey('settings')),
            matching: find.byType(Scrollable),
          )
          .first,
    );
    await tester.ensureVisible(update);
    await tester.pumpAndSettle();
    await tester.tap(update);
    await tester.pumpAndSettle();
    expect(find.text('已是最新版本'), findsOneWidget);
    expect(
      host.calls.any(
        (entry) => entry.$1 == 'checkUpdate' && entry.$2['version'] == '4.2.0',
      ),
      isTrue,
    );
    expect(tester.takeException(), isNull);
  });
}

Future<void> _switchPage(WidgetTester tester, String name) async {
  final destination = find.descendant(
    of: find.byType(NavigationSidebar),
    matching: find.text(name),
  );
  await tester.tap(destination);
  await tester.pumpAndSettle();
}

class _FakeHost {
  final calls = <(String, Json)>[];
  String name = 'SMSATBOX';
  int theme = 0;

  Future<Object?> request(String command, [Json payload = const {}]) async {
    calls.add((command, payload));
    switch (command) {
      case 'snapshot':
        return {
          'online': false,
          'status': '未找到模组串口',
          'themeMode': theme,
          'stats': {'total': 2, 'unread': 1, 'todaySms': 1, 'missedCall': 1},
        };
      case 'messages':
        return [
          {
            'id': 42,
            'number': '10086',
            'contactName': '仓库',
            'content': '快递验证码 2486',
            'code': '2486',
            'isRead': false,
            'occurredAt': '2026-12-27T12:30:00Z',
          },
        ];
      case 'calls':
        return [
          {
            'number': '10010',
            'content': '未接来电',
            'occurredAt': '2026-12-27T12:20:00Z',
          },
        ];
      case 'contacts':
        return [
          {'name': '测试联系人', 'number': '10086', 'group': '测试'},
        ];
      case 'esim':
        return {'support': 3, 'message': '设备未连接，无法检测 eSIM'};
      case 'settings':
        return {
          'databasePath': 'C:/test/smsatbox.db',
          'deviceName': name,
          'themeMode': theme,
        };
      case 'saveGeneral':
        name = payload['deviceName'] as String;
        theme = payload['themeMode'] as int;
        return null;
      case 'checkUpdate':
        return {'tag': 'v4.1.0', 'newer': false};
      case 'markRead':
        return null;
      default:
        throw StateError('Unexpected command: $command');
    }
  }
}
