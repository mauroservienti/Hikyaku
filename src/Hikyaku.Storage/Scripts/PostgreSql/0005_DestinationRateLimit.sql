-- A destination's optional rate limit, see docs/design.md section 3.5. No count means no limit.
ALTER TABLE {schema}."Destinations"
    ADD COLUMN "RateLimitCount" integer NULL,
    ADD COLUMN "RateLimitWindowSeconds" integer NULL,
    ADD COLUMN "RateLimitMode" text NULL,
    ADD COLUMN "RateLimitMaxDelaySeconds" integer NULL;
