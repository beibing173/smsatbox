import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:smsatbox/desktop_host.dart';

void main() {
  final executable = Platform.environment['SMSATBOX_TEST_HOST'];
  final skip = executable == null
      ? 'Build DesktopHost and set SMSATBOX_TEST_HOST first.'
      : false;

  test(
    'real backend preserves local preferences, reports errors, and exports CSV',
    () async {
      final directory = await Directory(
        '.dart_tool',
      ).absolute.createTemp('smsatbox-desktop-test-');
      addTearDown(() => directory.delete(recursive: true));
      final host = DesktopHostClient(
        executable: executable,
        dataDirectory: directory.path,
      );
      addTearDown(host.close);

      final replies = await Future.wait([
        host.request('snapshot'),
        host.request('messages'),
        host.request('contacts'),
      ]);
      expect(object(replies.first)['online'], isFalse);
      expect(replies[1], isEmpty);
      expect(replies[2], isEmpty);
      expect(object(await host.request('esim'))['usable'], isFalse);
      await expectLater(
        host.request('send', {'number': 'invalid', 'message': '测试'}),
        throwsA(
          isA<DesktopHostException>().having(
            (error) => error.message,
            'message',
            contains('有效的号码'),
          ),
        ),
      );

      await host.request('saveGeneral', {
        'deviceName': '本地联调设备',
        'themeMode': 1,
      });
      await host.request('saveServer', {
        'index': -1,
        'config': {
          'kind': 3,
          'name': '本地测试',
          'enabled': false,
          'url': 'http://127.0.0.1:9/',
        },
      });
      final csv = File.fromUri(directory.uri.resolve('smsatbox.csv'));
      expect(await host.request('exportCsv', {'path': csv.path}), 0);
      expect(await csv.readAsString(), contains('时间,类型,号码'));
      await host.close();

      final restarted = DesktopHostClient(
        executable: executable,
        dataDirectory: directory.path,
      );
      addTearDown(restarted.close);
      final settings = object(await restarted.request('settings'));
      expect(settings['deviceName'], '本地联调设备');
      expect(settings['themeMode'], 1);
      expect(objects(settings['servers']).single['name'], '本地测试');
      await restarted.request('deleteServer', {'index': 0});
      expect(object(await restarted.request('settings'))['servers'], isEmpty);
    },
    skip: skip,
  );

  test('real LAN service accepts the existing login and status flow', () async {
    final directory = await Directory(
      '.dart_tool',
    ).absolute.createTemp('smsatbox-desktop-lan-');
    addTearDown(() => directory.delete(recursive: true));
    final host = DesktopHostClient(
      executable: executable,
      dataDirectory: directory.path,
    );
    addTearDown(host.close);
    final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    final port = server.port;
    await server.close();
    final options = {
      'enabled': true,
      'port': port,
      'bind': '127.0.0.1',
      'code': 'test-only',
    };
    await host.request('saveWeb', options);
    expect(object(await host.request('settings'))['webEnabled'], isTrue);

    final http = HttpClient()..connectionTimeout = const Duration(seconds: 4);
    addTearDown(() => http.close(force: true));
    Uri url(String path) => Uri.http('127.0.0.1:$port', path);
    final anonymous = await (await http.getUrl(url('/api/status'))).close();
    expect(anonymous.statusCode, HttpStatus.unauthorized);
    await anonymous.drain<void>();

    final login = await http.postUrl(url('/login'));
    login.headers.contentType = ContentType.json;
    final loginBody = utf8.encode(jsonEncode({'code': 'test-only'}));
    login.contentLength = loginBody.length;
    login.add(loginBody);
    final response = await login.close();
    expect(response.statusCode, HttpStatus.ok);
    final token =
        object(jsonDecode(await utf8.decoder.bind(response).join()))['token']
            as String;

    final status = await http.getUrl(url('/api/status'));
    status.headers.set('x-token', token);
    final device = await status.close();
    expect(device.statusCode, HttpStatus.ok);
    expect(
      object(jsonDecode(await utf8.decoder.bind(device).join()))['online'],
      isFalse,
    );
    await host.request('saveWeb', {...options, 'enabled': false});
    expect(object(await host.request('settings'))['webEnabled'], isFalse);
  }, skip: skip);
}
