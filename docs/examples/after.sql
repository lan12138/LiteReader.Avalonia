WITH orders(order_id, region, amount_yuan, state) AS (
    VALUES (1, '华东', 120, 'paid'),
           (2, '华东',  30, 'refunded'),
           (3, '华南',  80, 'paid')
)
SELECT region,
       COUNT(*) AS paid_count,
       SUM(amount_yuan) AS paid_yuan
FROM orders
WHERE state = 'paid'
GROUP BY region
ORDER BY paid_yuan DESC, region;
