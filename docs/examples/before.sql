WITH orders(order_id, region, amount_yuan, state) AS (
    VALUES (1, '华东', 120, 'paid'),
           (2, '华东',  30, 'refunded'),
           (3, '华南',  80, 'paid')
)
SELECT region,
       COUNT(*) AS order_count,
       SUM(amount_yuan) AS total_yuan
FROM orders
GROUP BY region
ORDER BY region;
