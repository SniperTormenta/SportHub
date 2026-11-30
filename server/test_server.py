"""Интеграционные проверки выполняются только в отдельной временной базе."""
import concurrent.futures
import copy
import json
import os
import subprocess
import sys
import time
import unittest
import urllib.error
import urllib.request
import uuid
from psycopg.types.json import Jsonb
from app import connect, init_db, password_hash

BASE = 'http://127.0.0.1:18001/sporthub/api'
PASSWORD = 'test-password-for-isolated-db'


def call(path, method='GET', body=None, token=None):
    headers = {'Content-Type': 'application/json'}
    if token:
        headers['Authorization'] = 'Bearer ' + token
    request = urllib.request.Request(BASE + path, data=json.dumps(body).encode() if body is not None else None,
                                     headers=headers, method=method)
    try:
        response = urllib.request.urlopen(request, timeout=10)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        return response.status, json.load(response)


class ServerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not os.environ.get('PGDATABASE', '').startswith('sporthub_test_'):
            raise RuntimeError('Проверки разрешены только в sporthub_test_*')
        init_db()
        cls.process = subprocess.Popen([sys.executable, '-m', 'uvicorn', 'app:app', '--host', '127.0.0.1', '--port', '18001'],
                                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(100):
            try:
                if call('/health')[0] == 200:
                    return
            except OSError:
                time.sleep(.1)
        raise RuntimeError('Тестовый API не запустился')

    @classmethod
    def tearDownClass(cls):
        cls.process.terminate()
        cls.process.wait(timeout=10)

    def setUp(self):
        self.id = str(uuid.uuid4())
        self.doc = {'id': self.id, 'revision': 0, 'name': 'Проверка', 'isPublic': True,
                    'teams': [], 'matches': [], 'standings': [], 'statistics': {},
                    'organizerPasswordHash': 'must-not-be-public'}
        with connect() as db:
            db.execute('TRUNCATE history,sessions,accounts,tournaments,login_limits RESTART IDENTITY CASCADE')
            db.execute('INSERT INTO tournaments(id,document,export) VALUES (%s,%s,%s)',
                       (self.id, Jsonb(self.doc), Jsonb(self.doc)))
            for role in ['owner', 'editor']:
                db.execute('INSERT INTO accounts VALUES (%s,%s,%s,%s)', (role, password_hash(PASSWORD), self.id, role))
        self.path = '/tournaments/' + self.id

    def login(self, role='editor'):
        status, reply = call(self.path + '/session', 'POST', {'login': role, 'password': PASSWORD})
        self.assertEqual(status, 200)
        return reply['token']

    def payload(self):
        return {'document': copy.deepcopy(self.doc), 'export': copy.deepcopy(self.doc)}

    def test_public_and_no_secret(self):
        for path in ['/tournaments', self.path, self.path + '/export']:
            status, reply = call(path)
            self.assertEqual(status, 200)
            self.assertNotIn('must-not-be-public', json.dumps(reply))
        self.assertEqual(call('/tournaments/invalid')[0], 404)

    def test_unauthorized_and_wrong_tournament(self):
        self.assertEqual(call(self.path, 'PUT', self.payload())[0], 401)
        self.assertEqual(call(self.path + '/session', 'POST', {'login': 'editor', 'password': 'bad'})[0], 401)
        token = self.login()
        other = str(uuid.uuid4())
        payload = self.payload()
        for data in payload.values():
            data['id'] = other
        self.assertEqual(call('/tournaments/' + other, 'PUT', payload, token)[0], 401)

    def test_save_export_and_history(self):
        token = self.login()
        payload = self.payload()
        for data in payload.values():
            data['name'] = 'Новые результаты'
        self.assertEqual(call(self.path, 'PUT', payload, token), (200, {'revision': 1}))
        self.assertEqual(call(self.path + '/export')[1]['name'], 'Новые результаты')
        self.assertEqual(call(self.path, 'PUT', payload, token)[0], 409)
        with connect() as db:
            self.assertEqual(db.execute('SELECT count(*) AS n FROM history').fetchone()['n'], 1)

    def test_simultaneous_save(self):
        token = self.login()
        with concurrent.futures.ThreadPoolExecutor(2) as pool:
            results = list(pool.map(lambda _: call(self.path, 'PUT', self.payload(), token)[0], range(2)))
        self.assertEqual(sorted(results), [200, 409])

    def test_editor_cannot_hide_or_delete(self):
        token = self.login()
        payload = self.payload()
        payload['document']['isPublic'] = False
        self.assertEqual(call(self.path, 'PUT', payload, token)[0], 403)
        self.assertEqual(call(self.path, 'DELETE', {'revision': 0}, token)[0], 403)

    def test_logout_expiry_and_owner_delete(self):
        token = self.login('owner')
        self.assertEqual(call(self.path + '/session', 'DELETE', token=token)[0], 200)
        self.assertEqual(call(self.path, 'PUT', self.payload(), token)[0], 401)
        token = self.login('owner')
        with connect() as db:
            db.execute("UPDATE sessions SET expires_at=now()-interval '1 second'")
        self.assertEqual(call(self.path, 'PUT', self.payload(), token)[0], 401)
        token = self.login('owner')
        self.assertEqual(call(self.path, 'DELETE', {'revision': 0}, token)[0], 200)
        self.assertEqual(call(self.path)[0], 404)

    def test_validation_and_private(self):
        token = self.login('owner')
        payload = self.payload()
        payload['document']['teams'] = [{'id': 'bad'}]
        self.assertEqual(call(self.path, 'PUT', payload, token)[0], 422)
        payload = self.payload()
        payload['document']['isPublic'] = False
        self.assertEqual(call(self.path, 'PUT', payload, token)[0], 200)
        self.assertEqual(call('/tournaments')[1], [])
        self.assertEqual(call(self.path)[0], 401)
        self.assertEqual(call(self.path, token=token)[0], 200)
        self.assertEqual(call(self.path + '/export')[0], 401)

    def test_login_limit(self):
        for _ in range(10):
            self.assertEqual(call(self.path + '/session', 'POST', {'login': 'editor', 'password': 'bad'})[0], 401)
        self.assertEqual(call(self.path + '/session', 'POST', {'login': 'editor', 'password': PASSWORD})[0], 429)

    def test_remembered_session_and_revocation(self):
        status, reply = call(self.path + '/session', 'POST', {'login': 'editor', 'password': PASSWORD, 'remember': True})
        self.assertEqual(status, 200)
        self.assertIsNone(reply['expiresIn'])
        token = reply['token']
        self.assertEqual(call(self.path + '/session', token=token), (200, {'role': 'editor'}))
        with connect() as db:
            self.assertTrue(db.execute("SELECT expires_at = 'infinity'::timestamptz AS permanent FROM sessions").fetchone()['permanent'])
            db.execute("DELETE FROM sessions WHERE login='editor'")
        self.assertEqual(call(self.path + '/session', token=token)[0], 401)
        self.assertEqual(call(self.path, 'PUT', self.payload(), token)[0], 401)
        self.assertEqual(call(self.path + '/session', 'POST', {'login': 'editor', 'password': PASSWORD, 'remember': 'true'})[0], 422)


if __name__ == '__main__':
    unittest.main(verbosity=2)
