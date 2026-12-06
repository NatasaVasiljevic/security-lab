SELECT event_type, outcome, count(*) AS events
FROM audit.audit_events
WHERE correlation_id LIKE 'seed-s19-%'
GROUP BY event_type, outcome
ORDER BY event_type, outcome;

SELECT occurred_at, event_type, outcome, actor_kind, resource_type, resource_id, details
FROM audit.audit_events
WHERE course_id = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
ORDER BY occurred_at, id;
