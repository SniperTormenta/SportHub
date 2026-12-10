"""Проверки HTTP-контракта без подключения к пользовательской базе."""
import copy
import threading
import unittest
import uuid
from unittest.mock import patch

from fastapi.testclient import TestClient
from app import app, clean


class ValidationTests(unittest.TestCase):
    def setUp(self):
        self.identifier = str(uuid.uuid4())
        self.document = {'id': self.identifier, 'name': 'Проверка', 'revision': 0,
                         'isPublic': True, 'teams': [], 'matches': [],
                         'standings': [], 'statistics': {}}
        # Без контекстного менеджера lifespan не запускается: БД для этих тестов не нужна.
        self.client = TestClient(app)
        self.addCleanup(self.client.close)
        self.connection = patch('app.connect').start()
        self.addCleanup(patch.stopall)
        self.connection.side_effect = AssertionError('Невалидный запрос не должен обращаться к БД')

    def payload(self):
        return {'document': copy.deepcopy(self.document), 'export': copy.deepcopy(self.document)}

    def test_public_flag_requires_boolean(self):
        for value in [0, 1, None, 'true', [], {}]:
            for part in ['document', 'export']:
                payload = self.payload()
                payload[part]['isPublic'] = value
                for method, path in [('POST', '/tournaments'), ('PUT', '/tournaments/' + self.identifier)]:
                    with self.subTest(value=value, part=part, method=method):
                        response = self.client.request(method, '/sporthub/api' + path, json=payload)
                        self.assertEqual(response.status_code, 422)
        self.connection.assert_not_called()

    def test_revision_requires_bounded_integer(self):
        for revision in [None, True, False, -1, 0.5, '0', {}, [], 2**63 - 1, 2**100]:
            with self.subTest(revision=revision):
                payload = self.payload()
                payload['document']['revision'] = revision
                for method, body in [('PUT', payload), ('DELETE', {'revision': revision})]:
                    response = self.client.request(method, '/sporthub/api/tournaments/' + self.identifier, json=body)
                    self.assertEqual(response.status_code, 422)
        self.connection.assert_not_called()

    def test_create_and_save_reject_mismatched_export(self):
        for key, id_key in [('teams', 'id'), ('matches', 'Id')]:
            payload = self.payload()
            payload['document'][key] = [{id_key: str(uuid.uuid4())}]
            for method, path in [('POST', '/tournaments'), ('PUT', '/tournaments/' + self.identifier)]:
                with self.subTest(key=key, method=method):
                    self.assertEqual(self.client.request(method, '/sporthub/api' + path, json=payload).status_code, 422)
        self.connection.assert_not_called()

    def test_login_does_not_truncate_or_coerce_names(self):
        for name in [None, 42, [], {}, '', ' ', 'a' * 151]:
            for path in ['/session', '/tournaments/' + self.identifier + '/session']:
                with self.subTest(name=name, path=path):
                    response = self.client.post('/sporthub/api' + path, json={'login': name, 'password': 'test'})
                    self.assertEqual(response.status_code, 422)
        self.connection.assert_not_called()

    def test_private_fields_are_removed_recursively_regardless_of_case(self):
        value = {'name': 'Турнир', 'OrganizerPasswordHash': 'secret',
                 'nested': [{'SERVERADDRESS': 'secret', 'organizerLogin': 'secret', 'name': 'Команда'}]}
        self.assertEqual(clean(value), {'name': 'Турнир', 'nested': [{'name': 'Команда'}]})

    def test_slow_login_does_not_block_another_request(self):
        import asyncio
        import httpx

        entered, release = threading.Event(), threading.Event()

        def slow_database():
            entered.set()
            if not release.wait(5):
                raise RuntimeError('Обработка других запросов заблокирована')
            from fastapi import HTTPException
            raise HTTPException(503, 'Тестовая задержка БД')

        async def scenario():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://test') as client:
                task = asyncio.create_task(client.post('/sporthub/api/session', json={'login': 'editor', 'password': 'test'}))
                try:
                    self.assertTrue(await asyncio.to_thread(entered.wait, 2))
                    response = await asyncio.wait_for(client.get('/sporthub/api/nonexistent'), timeout=1)
                    self.assertEqual(response.status_code, 404)
                finally:
                    release.set()
                    self.assertEqual((await task).status_code, 503)

        self.connection.side_effect = slow_database
        asyncio.run(scenario())


if __name__ == '__main__':
    unittest.main(verbosity=2)
