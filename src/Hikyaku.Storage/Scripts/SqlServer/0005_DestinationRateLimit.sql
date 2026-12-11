-- A destination's optional rate limit, see docs/design.md section 3.5. No count means no limit.
ALTER TABLE {schema}.[Destinations] ADD
    [RateLimitCount] int NULL,
    [RateLimitWindowSeconds] int NULL,
    [RateLimitMode] nvarchar(20) NULL,
    [RateLimitMaxDelaySeconds] int NULL;
