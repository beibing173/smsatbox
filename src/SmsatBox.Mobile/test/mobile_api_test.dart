import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:smsatbox_mobile/mobile_api.dart';

void main() {
  test(
    'Android API recognizes a prefixed server URL and sends the correct request',
    () async {
      final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
      addTearDown(() => server.close(force: true));
      final requests = <String>[];
      server.listen((request) async {
        requests.add('${request.method} ${request.uri.path}');
        final response = request.response
          ..headers.contentType = ContentType.json;
        if (request.uri.path.endsWith('/auth/login')) {
          final body =
              jsonDecode(await utf8.decoder.bind(request).join()) as Json;
          expect(body['username'], 'test-user');
          response.write(jsonEncode({'access_token': 'fixture-token'}));
        } else if (request.headers.value('authorization') ==
            'Bearer fixture-token') {
          response.write(
            jsonEncode({
              'items': [
                {'id': 1, 'sender': '10086'},
              ],
            }),
          );
        } else {
          response.statusCode = 401;
          response.write('{"detail":"需要登录"}');
        }
        await response.close();
      });
      final api = MobileApi('http://127.0.0.1:${server.port}/box/api/v1/');
      addTearDown(api.close);
      await expectLater(api.get('/messages'), throwsA(isA<ApiError>()));
      final login = await api.request(
        'POST',
        '/auth/login',
        body: {'username': 'test-user', 'password': 'fixture'},
      );
      api.token = login['access_token'] as String;
      final result = await api.get('/messages', {'limit': '50'});
      expect(rows(result['items']).single['sender'], '10086');
      expect(requests, [
        'GET /box/api/v1/messages',
        'POST /box/api/v1/auth/login',
        'GET /box/api/v1/messages',
      ]);
    },
  );
  test('eSIM scanner accepts the LPA formats accepted by the 3.0 server', () {
    expect(
      parseEsimActivation(r' LPA:1$smdp.example$test '),
      r'LPA:1$smdp.example$test',
    );
    expect(parseEsimActivation(r'lpa:smdp$bad'), isNull);
    expect(parseEsimActivation(r'LPA1$smdp.example$test'), isNotNull);
    expect(parseEsimActivation(r'LPA:$smdp.example$test'), isNotNull);
    expect(parseEsimActivation(r'LPA:1$$test'), isNull);
  });
}
