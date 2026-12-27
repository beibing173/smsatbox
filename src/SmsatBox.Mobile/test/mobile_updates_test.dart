import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:smsatbox_mobile/mobile_updates.dart';

void main() {
  test('stable release versions compare numerically', () {
    final release = MobileRelease('v4.10.0');
    expect(release.isNewerThan('4.9.9'), isTrue);
    expect(release.isNewerThan('4.10.0-beta.1'), isTrue);
    expect(release.isNewerThan('4.10.0+41000'), isFalse);
    expect(release.isNewerThan('4.10.1'), isFalse);
    expect(() => MobileRelease('v4.10.0-beta.1'), throwsFormatException);
  });

  test('requests the stable release and handles invalid replies', () async {
    final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    addTearDown(() => server.close(force: true));
    var status = HttpStatus.ok;
    var prerelease = false;
    server.listen((request) async {
      request.response
        ..statusCode = status
        ..write(
          jsonEncode({
            'tag_name': 'v4.1.0',
            'draft': false,
            'prerelease': prerelease,
          }),
        );
      await request.response.close();
    });
    final endpoint = Uri.http(
      '${server.address.host}:${server.port}',
      '/latest',
    );
    expect((await checkSmsatboxUpdate(endpoint: endpoint)).tag, 'v4.1.0');
    prerelease = true;
    await expectLater(
      checkSmsatboxUpdate(endpoint: endpoint),
      throwsFormatException,
    );
    status = HttpStatus.serviceUnavailable;
    await expectLater(
      checkSmsatboxUpdate(endpoint: endpoint),
      throwsA(isA<HttpException>()),
    );
  });
}
