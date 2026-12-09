# C109 Temporary Conversation Service

Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.

The API exposes the c0.2 conversation routes at `/core/v0.2/` and persists conversations, current scope references, and messages in the configured MongoDB database's existing `conversations` collection.

Set `MongoDB__ConnectionString` and `MongoDB__DatabaseName` in the environment. The database must be on a MongoDB replica set with a writable primary and provide the existing history index `{ type: 1, "conversation.id": 1, sequence: -1 }`. Configuration changes apply after restart. MongoDB authentication credentials belong in the connection string.
