-- Where a failed message failed, from its MessageFailed, so the events that follow it, which carry only the failed
-- message ID, can be matched against endpoint rules, see docs/design.md section 3.3
ALTER TABLE {schema}.[SubjectStates] ADD
    [EndpointName] nvarchar(400) NULL,
    [MessageType] nvarchar(1000) NULL;
