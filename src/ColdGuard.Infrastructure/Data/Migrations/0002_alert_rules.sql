-- The alerting policy, as data. See docs/SPECIFICATION.md §6 for the reasoning behind each number.
-- margin: distance inside the room's withstand limit at which the rule fires (negative = beyond it).

INSERT INTO alert_rules (code, name, metric, direction, basis, margin, forecast_horizon_hours, severity, description) VALUES
('TEMP_HIGH_OBS_WARN', 'Heat approaching limit (observed)',  'Temperature', 'High', 'Observation',  3, NULL, 'Warning',
 'Observed outside temperature is within 3 °C of the room''s heat limit.'),
('TEMP_HIGH_OBS_CRIT', 'Heat at/over limit (observed)',       'Temperature', 'High', 'Observation',  0, NULL, 'Critical',
 'Observed outside temperature has reached the room''s heat limit.'),
('TEMP_HIGH_FC_WARN',  'Heatwave forecast',                    'Temperature', 'High', 'Forecast',     0,   48, 'Warning',
 'Forecast reaches the room''s heat limit within 48 h. Predicted, not measured: warning only.'),
('TEMP_HIGH_FC_CRIT',  'Severe heatwave forecast',             'Temperature', 'High', 'Forecast',    -3,   24, 'Critical',
 'Forecast exceeds the heat limit by 3 °C or more within 24 h: too close and too large to wait for confirmation.'),
('TEMP_LOW_OBS_WARN',  'Cold approaching limit (observed)',   'Temperature', 'Low',  'Observation',  2, NULL, 'Warning',
 'Observed outside temperature is within 2 °C of the room''s cold limit.'),
('TEMP_LOW_OBS_CRIT',  'Cold at/under limit (observed)',      'Temperature', 'Low',  'Observation',  0, NULL, 'Critical',
 'Observed outside temperature has reached the room''s cold limit.'),
('TEMP_LOW_FC_WARN',   'Cold snap forecast',                   'Temperature', 'Low',  'Forecast',     0,   48, 'Warning',
 'Forecast reaches the room''s cold limit within 48 h.'),
('HUM_HIGH_OBS_WARN',  'Humidity approaching limit (observed)','Humidity',   'High', 'Observation',  5, NULL, 'Warning',
 'Observed outside humidity is within 5 points of the room''s humidity limit.'),
('HUM_HIGH_OBS_CRIT',  'Humidity at/over limit (observed)',   'Humidity',    'High', 'Observation',  0, NULL, 'Critical',
 'Observed outside humidity has reached the room''s humidity limit.'),
('HUM_HIGH_FC_WARN',   'Humidity spike forecast',             'Humidity',    'High', 'Forecast',     0,   24, 'Warning',
 'Forecast humidity reaches the room''s limit within 24 h.'),
('HUM_LOW_OBS_WARN',   'Air too dry (observed)',              'Humidity',    'Low',  'Observation',  0, NULL, 'Warning',
 'Observed outside humidity has fallen to the room''s low-humidity limit.'),
('DATA_STALE',         'Weather data missing',                'DataFreshness','None','Observation',  0, NULL, 'Warning',
 'No successful weather fetch for the location within Alerting:StaleAfterMinutes. Raised once per location.');
