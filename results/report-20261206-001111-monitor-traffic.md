## Results by configuration

| Metric | D. Tuned, no pin |
| --- | --- |
| Runs (errors) | 10 (0) |
| Tools listed to the model | 2 |
| Input tokens per request, average | 4,978 |
| Input tokens on the first model call, average | 434 |
| Output tokens per request, average | 432 |
| Wrong first tool | 2 of 10 (20%) |
| Expected tool never called | 1 of 10 |
| Answered without any tool | 0 |
| Model calls per request, average | 3.40 |
| Response time, median | 6.74 s |
| Response time, 90th percentile | 11.91 s |

Model: gpt-5-mini. Total tokens in this run: 49,775 input, 4,317 output.

## Wrong first tool, by message

| Message | Config | Expected | First tool | Searched for |
| --- | --- | --- | --- | --- |
| s3 (rep 1) | D | report_missing_parcel | track_shipment | order lookup order 51650 tracking delivered |
| s4 (rep 1) | D | request_redelivery | change_delivery_date | reschedule delivery order courier missed come back tomorrow order number 51650 |
